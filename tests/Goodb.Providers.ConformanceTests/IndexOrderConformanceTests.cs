using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Migrations of indexes (063) that a database takes in another order, or whose names meet on the way.</summary>
public sealed class IndexOrderConformanceTests
{
    private const string Created =
        "create module moved; create "
        + "entity Item { id: Int @primary; v: Int; w: Int; rules { unique(v, where: w > 1, name: \"ix\") } }";

    private const string First =
        "module moved; alter entity Item { remove index(name: \"ix\"); add unique(w, where: v > 0, name: \"ix\") }";

    private const string Second =
        "module moved; alter entity Item { remove index(name: \"ix\"); add unique(v, where: w > 5, name: \"ix\") }";

    // The index that the database would be left with is not the one that the files end with.
    [Test]
    [Arguments(First, Second)]
    [Arguments(Second, First)]
    public async Task Another_order_that_leaves_another_index_is_refused_on_both(
        string late,
        string early
    )
    {
        var applied = new[] { ("base", Created), ("early", early) };
        var merged = new[] { ("base", Created), ("early", early), ("late", late) };
        var rebased = new[] { ("base", Created), ("late", late), ("early", early) };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(applied), SqliteDirectory(applied));

        var (postgres, sqlite) = await databases.TryApplyAsync(
            Directory(rebased),
            SqliteDirectory(rebased)
        );

        await Assert.That(postgres.Refusal?.Code).IsEqualTo("ORM242");
        await Assert.That(sqlite.Refusal?.Code).IsEqualTo("ORM242");

        // A whole command, which can take the options of the command in use.
        await Assert
            .That(sqlite.Refusal?.Message)
            .Contains("then mark applied ('goodb migration mark <name> --applied')");

        await databases.ApplyAsync(Directory(merged), SqliteDirectory(merged));
    }

    // Both ran, so recording them again in the order of the files would hide what differs.
    [Test]
    public async Task Migrations_that_ran_in_another_order_are_told_to_keep_the_order_of_the_database()
    {
        var applied = new[] { ("base", Created), ("early", First), ("late", Second) };
        // A pending one stands before them, which is no lost record.
        const string Extra = "module moved; alter entity Item { add x: Int? }";

        var rebased = new[]
        {
            ("base", Created),
            ("extra", Extra),
            ("late", Second),
            ("early", First),
        };

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(applied), SqliteDirectory(applied));

        var (postgres, sqlite) = await databases.TryApplyAsync(
            Directory(rebased),
            SqliteDirectory(rebased)
        );

        await Assert
            .That(postgres.Refusal?.Message)
            .Contains("in another order than the files, this one: base, early, late.")
            .And.DoesNotContain("--forget");

        await Assert.That(sqlite.Refusal?.Code).IsEqualTo("ORM242");
    }

    // SQLite has none of the index either way.
    [Test]
    public async Task Another_order_of_an_index_of_PostgreSQL_is_nothing_to_SQLite()
    {
        const string Plain =
            "create module moved; create entity Item { id: Int @primary; v: Int; w: Int }";

        const string Added =
            "module moved; alter entity Item { add postgres::index(v, name: \"ix\") }";

        const string Replaced =
            "module moved; alter entity Item { add postgres::index(w, name: \"iy\") }";

        var applied = new[] { ("base", Plain), ("added", Added) };
        var rebased = new[] { ("base", Plain), ("replaced", Replaced), ("added", Added) };
        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(applied), SqliteDirectory(applied));
        await databases.ApplyAsync(Directory(rebased), SqliteDirectory(rebased));
    }

    // One takes the name before the other gives it up, and the file is right as a whole.
    [Test]
    public async Task An_index_takes_the_name_of_one_that_a_later_statement_removes()
    {
        const string Two =
            "create module moved; create entity One { id: Int @primary; v: Int @index(name: \"ix\") }; "
            + "create entity Two { id: Int @primary; v: Int }";

        const string Swapped =
            "module moved; alter entity Two { add index(v, name: \"ix\") }; "
            + "alter entity One { remove index(name: \"ix\") }";

        await using var databases = await BothAsync.CreateAsync();

        await databases.ApplyAsync(Directory(Two, Swapped), SqliteDirectory(Two, Swapped));
    }

    // A table taking the former name of a @unique constraint that is renamed in the same migration must not hit 42P07.
    [Test]
    [Arguments(
        "create module moved; create entity One { id: Int @primary; v: Int @unique(name: \"taken\") }; create entity Two { id: Int @primary }",
        "module moved; rename entity Two to Taken; alter entity One { remove unique(v); add unique(v, name: \"kept\") }"
    )]
    [Arguments(
        "create module moved; create entity One { id: Int @primary; v: Int @unique }; create entity Two { id: Int @primary }",
        "module moved; rename entity Two to OneVKey; alter entity One { rename v to w }"
    )]
    [Arguments(
        "create module moved; create entity One { id: Int @primary; v: Int @unique(name: \"taken\") }",
        "module moved; rename entity One to Taken; alter entity Taken { remove unique(v); add unique(v, name: \"kept\") }"
    )]
    [Arguments(
        "create module moved; create entity One { id: Int @primary; v: Int @unique(name: \"taken\") }",
        "module moved; create entity Taken { id: Int @primary }; alter entity One { remove unique(v); add unique(v, name: \"kept\") }"
    )]
    [Arguments(
        "create module moved; create entity One { id: Int @primary; v: Int @unique(name: \"taken\") }; create entity Two { id: Int @primary }",
        "module moved; rename entity Two to Taken; alter entity One { remove constraint \"taken\"; add unique(v, name: \"kept\") }"
    )]
    [Arguments(
        "create module a @schema(\"a\"); create entity One { id: Int @primary; v: Int @unique(name: \"taken\") }; create module b @schema(\"b\"); create entity One { id: Int @primary }",
        "alter module a @schema(\"b\"); rename entity b.One to Taken; alter entity a.One { remove unique(v); add unique(v, name: \"kept\") }"
    )]
    public async Task A_table_takes_the_former_name_of_a_renamed_unique_constraint(
        string initial,
        string renamed
    )
    {
        await using var databases = await BothAsync.CreateAsync();

        await databases.ApplyAsync(Directory(initial, renamed), SqliteDirectory(initial, renamed));
    }

    // The check of SQLite that has the same name was removed by no one (061): it follows the column that is renamed, and
    // a table that has to be built again is refused.
    [Test]
    [Arguments("", "")]
    [Arguments("alter other: Int @default(1); ", "ORM249")]
    public async Task A_check_of_PostgreSQL_that_is_written_again_says_nothing_of_that_of_SQLite(
        string also,
        string refusal
    )
    {
        const string Both =
            "create module moved; create "
            + ""
            + "entity Item { id: Int @primary; code: Int; other: Int; rules { postgres::check(\"code > 0\", language: \"sql\", name: \"x\"); sqlite::check(\"code > 0\", language: \"sql\", name: \"x\") } }";

        var renamed =
            $"module moved; alter entity Item {{ rename code to sku; add code: Int?; {also}"
            + "remove postgres::check(name: \"x\"); "
            + "add postgres::check(\"sku > 0\", language: \"sql\", name: \"x\") }";

        await using var databases = await BothAsync.CreateAsync();

        var (postgres, sqlite) = await databases.TryApplyAsync(
            Directory(Both, renamed),
            SqliteDirectory(Both, renamed)
        );

        await Assert.That(postgres.Refusal?.Message ?? string.Empty).IsEqualTo(string.Empty);
        await Assert.That(sqlite.Refusal?.Code ?? string.Empty).IsEqualTo(refusal);

        if (refusal.Length == 0)
        {
            await databases.RefusesAsync(
                "x",
                "INSERT INTO ITEM (id, sku, code, other) VALUES (1, -1, 1, 1)"
            );
        }
    }
}
