using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 116: the column that the database computes and keeps, through the migrations that add it, change what it is
/// computed from, change what it reads, take it from a database that has it, and remove it.
/// </summary>
public sealed class KeptColumnMigrationConformanceTests
{
    private const string Table =
        "create module shop; create entity Payment { id: Int @primary; low: Int; high: Int?; code: String; note: String? }";

    private const string Added =
        "alter entity Payment { add top: Int @stored(high ?? low); add index(top, name: \"by_top\") }";

    private const string Adopted = "alter entity Payment { adopt top: Int @stored(high ?? low) }";

    private const string Rows =
        "(id, low, high, code) VALUES (1, 10, NULL, 'a'), (2, 20, 25, 'b'), (3, 30, 5, 'c')";

    private static readonly (string Text, string Column, string Table, string Values)[] Steps =
    [
        (Added, "top", "payment", "10 25 5"),
        ("alter entity Payment { rename high to peak }", "top", "payment", "10 25 5"),
        ("alter entity Payment { alter top: Int @stored(low + 1) }", "top", "payment", "11 21 31"),
        // What PostgreSQL alters under no column that reads it.
        (
            "alter entity Payment { alter low: Long; alter top: Long @stored(low + 1) }",
            "top",
            "payment",
            "11 21 31"
        ),
        // SQLite makes the table again.
        ("alter entity Payment { alter note: String = \"none\" }", "top", "payment", "11 21 31"),
        ("alter entity Payment { rename top to most }", "most", "payment", "11 21 31"),
        ("rename entity Payment to Receipt", "most", "receipt", "11 21 31"),
        (
            "alter entity Receipt { alter most: Long? @stored(peak ?? low) }",
            "most",
            "receipt",
            "10 25 5"
        ),
    ];

    // 086: the column of the member stays, and so does what the database computes from it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_it_is_computed_from_becomes_a_value_and_a_relation_again(string provider)
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);

        var texts = new List<string>
        {
            "create module shop; create entity Till { id: Int @primary }; "
                + "create entity Payment { id: Int @primary; till: Till; twice: Int @stored(till.id * 2) @index }",
        };

        await database.AppliesAsync([.. texts]);
        await database.ExecuteAsync($"INSERT INTO {database.Name("till")} (id) VALUES (4)");

        await database.ExecuteAsync(
            $"INSERT INTO {database.Name("payment")} (id, till_id) VALUES (1, 4)"
        );

        foreach (var member in new[] { "till: Int @column(\"till_id\")", "till: Till" })
        {
            texts.Add($"alter entity Payment {{ alter {member} }}");
            await database.AppliesAsync([.. texts]);

            var found = await database.RowsAsync($"SELECT twice FROM {database.Name("payment")}");

            await Assert.That(string.Join(' ', found)).IsEqualTo("8").Because(member);
            await database.IsUpToDateAsync([.. texts]);
        }
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_column_has_what_it_is_computed_from_after_each_change(string provider)
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);
        await database.AppliesAsync(Table);
        await database.ExecuteAsync($"INSERT INTO {database.Name("payment")} {Rows}");
        var texts = new List<string> { Table };

        foreach (var (text, column, table, values) in Steps)
        {
            texts.Add(text);
            await database.AppliesAsync([.. texts]);

            var found = await database.RowsAsync(
                $"SELECT {column} FROM {database.Name(table)} ORDER BY id"
            );

            await Assert.That(string.Join(' ', found)).IsEqualTo(values).Because(text);
            await database.IsUpToDateAsync([.. texts]);
        }

        // The index over the member came back with each column that was made again.
        await Assert
            .That(
                await database.PlanAsync(
                    $"SELECT id FROM {database.Name("receipt")} WHERE most = 25"
                )
            )
            .Contains("by_top");

        texts.Add("alter entity Receipt { remove index(name: \"by_top\"); drop most }");
        var report = await database.ApplyAsync(allowDestructive: false, [.. texts]);

        await Assert.That(report.Refusal?.Message).IsNull();
        await database.IsUpToDateAsync([.. texts]);

        await Assert
            .That(await database.RowsAsync($"SELECT count(*) FROM {database.Name("receipt")}"))
            .IsEquivalentTo(["3"]);
    }

    // SQLite makes the table again for it, which no script does.
    [Test]
    public async Task A_script_makes_the_column_on_postgres_and_is_refused_on_sqlite()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var texts = new[] { Table, "sql { INSERT INTO shop.payment " + Rows + " }" }
            .Concat(Steps.Take(3).Select(x => x.Text))
            .ToArray();

        var script = ScriptOf(Directory(texts), texts.Length);

        await Assert.That(script.Refusal?.Message).IsNull();
        await Assert.That(await database.RunWithPsqlAsync(script.Script!)).IsEqualTo(string.Empty);

        await Assert
            .That(await database.RowsAsync("SELECT top FROM shop.payment ORDER BY id"))
            .IsEquivalentTo(["11", "21", "31"]);

        var status = await IndexDrift.StatusAsync(database, texts);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);

        var refused = ScriptOf(SqliteDirectory([Table, Added]), 2);

        await Assert.That(refused.Refusal?.Code).IsEqualTo("ORM243");
        await Assert.That(ScriptOf(SqliteDirectory([Table, Added]), 1).Refusal).IsNull();
    }

    private static ScriptReport ScriptOf(PreparedDirectory directory, int to) =>
        MigrationScript.Write(
            directory.Sequence,
            AppliedDatabase.ToolVersion,
            to: to,
            allowDestructive: true
        );

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_column_that_goes_with_what_it_reads_is_dropped_before_it(string provider)
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);

        var texts = new[]
        {
            Table,
            Added,
            "alter entity Payment { remove index(name: \"by_top\"); drop top; drop high }",
        };

        await database.AppliesAsync(texts);
        await database.IsUpToDateAsync(texts);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task It_is_made_with_its_table_and_nobody_writes_it(string provider)
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);

        const string created =
            "create module shop; create entity Payment { id: Int @primary; low: Int; high: Int?; code: String; "
            + "top: Int @stored(high ?? low); rules { unique(top, id) } }";

        const string written =
            "insert Payment p { p.id = 1; p.low = 4; p.code = \"a\" }\n"
            + "update Payment p where p.top == 4 set { p.high = 9 }";

        await database.AppliesAsync(created, written);
        await database.IsUpToDateAsync(created, written);

        await Assert
            .That(await database.RowsAsync($"SELECT top FROM {database.Name("payment")}"))
            .IsEquivalentTo(["9"]);
    }

    [Test]
    [Arguments("postgres", "coalesce(high, low)", "")]
    [Arguments("sqlite", "coalesce(high, low)", "")]
    [Arguments(
        "postgres",
        "coalesce(high, 0)",
        "it is computed as COALESCE(high, 0), and not as COALESCE(high, low)"
    )]
    [Arguments("sqlite", "coalesce(high, 0)", "coalesce")]
    public async Task A_column_that_is_there_is_adopted_when_it_is_the_one_and_no_other(
        string provider,
        string byHand,
        string difference
    )
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);
        await database.AppliesAsync(Table);
        await database.MakeAgainWithAsync($"GENERATED ALWAYS AS ({byHand}) STORED NOT NULL");

        var report = await database.ApplyAsync(allowDestructive: false, Table, Adopted);

        if (difference.Length == 0)
        {
            await Assert.That(report.Refusal?.Message).IsNull();
            await database.IsUpToDateAsync(Table, Adopted);

            // It is of the migrations from here on, and a later one makes it again.
            await database.AppliesAsync(
                Table,
                Adopted,
                "alter entity Payment { alter top: Int @stored(low) }"
            );

            return;
        }

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(report.Refusal?.Message).Contains(difference);
    }

    // One COALESCE inside another is the chain of '??', as for an index (#409).
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_chain_that_somebody_nested_is_adopted(string provider)
    {
        const string chained =
            "alter entity Payment { adopt top: Int @stored(high ?? high ?? low) }";

        await using var database = await KeptColumnDatabase.CreateAsync(provider);
        await database.AppliesAsync(Table);

        await database.MakeAgainWithAsync(
            "GENERATED ALWAYS AS (coalesce(high, coalesce(high, low))) STORED NOT NULL"
        );

        await database.AppliesAsync(Table, chained);
        await database.IsUpToDateAsync(Table, chained);
    }

    [Test]
    [Arguments("postgres", "")]
    [Arguments("sqlite", "")]
    [Arguments("postgres", "GENERATED ALWAYS AS (coalesce(high, low)) VIRTUAL")]
    [Arguments("sqlite", "GENERATED ALWAYS AS (coalesce(high, low)) VIRTUAL")]
    public async Task A_column_that_is_not_kept_is_not_adopted(string provider, string byHand)
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);

        if (byHand.Length > 0 && !await database.HasVirtualColumnsAsync())
        {
            return;
        }

        await database.AppliesAsync(Table);
        await database.MakeAgainWithAsync(byHand);

        var report = await database.ApplyAsync(allowDestructive: false, Table, Adopted);

        await Assert.That(report.Refusal?.Code).IsEqualTo("ORM575");

        await Assert
            .That(report.Refusal?.Message)
            .Contains("it is no column that the database computes and keeps");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Another_expression_in_the_database_is_told_by_status_and_by_baseline(
        string provider
    )
    {
        await using var database = await KeptColumnDatabase.CreateAsync(provider);
        await database.AppliesAsync(Table);

        await database.MakeAgainWithAsync(
            "GENERATED ALWAYS AS (coalesce(high, 0)) STORED NOT NULL"
        );

        const string created =
            "create module shop; create entity Payment { id: Int @primary; low: Int; high: Int?; code: String; "
            + "note: String?; top: Int @stored(high ?? low) }";

        var recorded = await database.BaselineAsync(created);

        await Assert.That(recorded.Refusal?.Message).IsNull();

        await Assert
            .That(string.Join('\n', recorded.Notes))
            .Contains("is not as the migrations have it");

        var status = await database.StatusAsync(created);

        await Assert.That(status.Divergences.Select(x => x.Code)).IsEquivalentTo(["ORM665"]);
        await Assert.That(status.Divergences[0].Message).Contains("Make it again as: \"top\"");
    }
}
