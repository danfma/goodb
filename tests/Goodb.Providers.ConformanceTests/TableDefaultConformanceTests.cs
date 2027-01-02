using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;
using Goodb.Providers.ConformanceTests.Schema.TableDefaults;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 125: an insert leaves out what the schema has a default for, and the row gets the <c>DEFAULT</c> of its table. The
/// tables of most tests have another one than the schema, which tells who filled the column.
/// </summary>
public sealed class TableDefaultConformanceTests
{
    private const string OfTheTable = "table/warm/8/x/y";

    private const string OfTheSchema = "plain/calm/3//";

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_table_that_Goodb_makes_gives_what_the_schema_says(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var memo = await session.AddMemo(1, "a");

        await Assert.That(Text(memo)).IsEqualTo(OfTheSchema);
        await Assert.That(memo.Version).IsEqualTo(0);

        await Assert
            .That((DateTime.UtcNow - memo.CreatedAt).Duration())
            .IsLessThan(TimeSpan.FromMinutes(5));
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_returns_what_the_table_filled(string provider)
    {
        await using var harness = await OtherDefaultsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var memo = await session.AddMemo(1, "a");

        await Assert.That(Text(memo)).IsEqualTo(OfTheTable);
        await Assert.That(memo.CreatedAt.Year).IsEqualTo(2001);
        await Assert.That(memo.Version).IsEqualTo(0);

        var given = await session.AddMemoOfKind(2, "a", "own", ["z"]);

        await Assert.That(Text(given)).IsEqualTo("own/warm/8/z/y");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task Each_row_of_a_list_gets_what_the_table_fills(string provider)
    {
        await using var harness = await OtherDefaultsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var memos = await session.AddMemos([new(3, "c"), new(1, "a"), new(2, "b")]);

        await Assert
            .That(memos.Select(x => x.Id))
            .IsEquivalentTo([3, 1, 2], CollectionOrdering.Matching);

        await Assert.That(memos.Select(Text).Distinct()).IsEquivalentTo([OfTheTable]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_upsert_leaves_the_defaults_to_the_table_and_the_row_that_is_there_as_it_is(
        string provider
    )
    {
        await using var harness = await OtherDefaultsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That(Text(await session.PutMemo(1, "a"))).IsEqualTo(OfTheTable);

        await session.AddMemoOfKind(2, "b", "own", ["z"]);
        var again = await session.PutMemo(2, "c");

        await Assert.That(Text(again)).IsEqualTo("own/warm/9/z/y");
        await Assert.That(again.What).IsEqualTo("c");
        await Assert.That(again.Version).IsEqualTo(1);

        var listed = await session.PutMemos([new(2, "d"), new(5, "e")]);

        await Assert
            .That(listed.OrderBy(x => x.Id).Select(Text))
            .IsEquivalentTo(["own/warm/9/z/y", OfTheTable]);

        await Assert
            .That(async () => await session.PutMemos([new(7, "x"), new(7, "y")]))
            .Throws<DuplicateKeyInListException>();
    }

    // The statement looks for the row by the key, so it has to be the one that it wrote.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_default_of_the_key_that_a_row_is_looked_for_by_is_written(string provider)
    {
        await using var harness = await OtherDefaultsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var first = await session.KeepMemo(1, "a");
        var second = await session.KeepMemo(2, "a");

        await Assert.That(Text(first)).IsEqualTo("plain/warm/8/x/y");
        await Assert.That(second.Id).IsEqualTo(1);

        var listed = await session.KeepMemos([new(3, "b"), new(4, "a")]);

        await Assert
            .That(listed.Select(x => x.Id))
            .IsEquivalentTo([3, 1], CollectionOrdering.Matching);

        await Assert.That(Text(listed[0])).IsEqualTo("plain/warm/8/x/y");
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_items_that_are_discarded_are_told_from_the_others(string provider)
    {
        await using var harness = await OtherDefaultsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddMemo(1, "a");

        var memos = await session.DiscardMemos([
            new(4, "d"),
            new(9, "a"),
            new(1, "x"),
            new(3, "c"),
        ]);

        await Assert
            .That(memos.Select(x => x.Id))
            .IsEquivalentTo([4, 3], CollectionOrdering.Matching);

        await Assert.That(memos.Select(Text).Distinct()).IsEquivalentTo([OfTheTable]);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_binding_holds_what_the_table_filled(string provider)
    {
        await using var harness = await OtherDefaultsAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var memo = await session.AddMemoAs(1, 2, "a");

        await Assert.That(memo.What).IsEqualTo("table");
    }

    // The place in the list of the owner is computed from what the insert gives it.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_child_of_a_list_gets_its_place_and_its_defaults(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddShelf(1, "top");

        var first = await session.Shelve(1, new ShelfKey(1));
        var second = await session.Shelve(2, new ShelfKey(1));

        await Assert.That(second.Place).IsEqualTo(first.Place + 1);
        await Assert.That(second.Kind).IsEqualTo("plain");
        await Assert.That(second.Tags).IsEmpty();
    }

    // The key that is given is held to the region, and the place is looked for in that region.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_default_that_a_reference_shares_is_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);

        await harness.ExecuteAsync(
            provider == "postgres"
                ? "ALTER TABLE table_defaults.crate ALTER COLUMN region SET DEFAULT 8, ALTER COLUMN label SET DEFAULT 'table'"
                : """
                DROP TABLE "table_defaults.crate";
                CREATE TABLE "table_defaults.crate" (
                  "id" INTEGER NOT NULL PRIMARY KEY, "region" INTEGER NOT NULL DEFAULT 8, "rack_id" INTEGER NOT NULL,
                  "place" INTEGER NOT NULL, "label" TEXT NOT NULL DEFAULT 'table')
                """
        );

        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddRack(7, 1);

        var first = await session.RackCrate(1, new RackKey(7, 1));
        var second = await session.RackCrate(2, new RackKey(7, 1));

        await Assert.That(first.Region).IsEqualTo(7);
        await Assert.That(first.Label).IsEqualTo("table");
        await Assert.That(second.Place).IsEqualTo(first.Place + 1);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task An_insert_that_writes_nothing_has_the_whole_row_from_the_table(
        string provider
    )
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        var blank = await session.AddBlank(new HashSet<string> { "n" });

        await Assert.That(blank.Kind).IsEqualTo("plain");
        await Assert.That(blank.Tags).IsEmpty();
    }

    // SQLite numbers such a key itself, and never looks at its DEFAULT.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_key_of_one_number_has_the_default_of_the_schema(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await Assert.That((await session.AddNumbered("a")).Id).IsEqualTo(41);
    }

    // The rows are held to the condition of the index before they are written, for the same key twice in the list.
    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task What_the_condition_of_an_index_reads_is_written(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();

        await session.PutSlots([new(1, "a")]);
        var again = await session.PutSlots([new(2, "a"), new(3, "b")]);

        await Assert
            .That(again.Select(x => $"{x.Id}:{x.State}:{x.Label}"))
            .IsEquivalentTo(["1:open:again", "3:open:plain"]);

        await Assert
            .That(async () => await session.PutSlots([new(4, "c"), new(5, "c")]))
            .Throws<DuplicateKeyInListException>();
    }

    [Test]
    public async Task A_role_that_may_write_the_other_columns_alone_inserts_on_PostgreSQL()
    {
        await using var harness = await ProviderHarness.CreateAsync("postgres");
        var role = "goodb_cols_" + Guid.NewGuid().ToString("N")[..8];

        await harness.ExecuteAsync(
            $"""
            CREATE ROLE "{role}" LOGIN PASSWORD 'secret';
            GRANT USAGE ON SCHEMA table_defaults TO "{role}";
            GRANT SELECT, INSERT (id, what, version) ON table_defaults.memo TO "{role}";
            """
        );

        var connection = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            Username = role,
            Password = "secret",
        };

        await using var factory = GoodbPostgres.CreateSessionFactory(connection.ConnectionString);
        await using var session = await factory.OpenSessionAsync();

        await Assert.That(Text(await session.AddMemo(1, "a"))).IsEqualTo(OfTheSchema);
        await Assert.That((await session.AddMemos([new(2, "b")])).Count).IsEqualTo(1);

        var refused = await Assert
            .That(async () => await session.AddMemoOfKind(3, "c", "own", []))
            .Throws<DbException>();

        await Assert.That(refused!.SqlState).IsEqualTo("42501");
    }

    private static string Text(Memo memo) =>
        $"{memo.Kind}/{memo.Mood}/{memo.Size}/{string.Join(",", memo.Tags)}/{string.Join(",", memo.Marks.Keys)}";

    private static async Task<ProviderHarness> OtherDefaultsAsync(string provider)
    {
        var harness = await ProviderHarness.CreateAsync(provider);

        if (provider == "postgres")
        {
            await harness.ExecuteAsync(
                """
                ALTER TABLE table_defaults.memo
                  ALTER COLUMN kind SET DEFAULT 'table',
                  ALTER COLUMN mood SET DEFAULT 'warm',
                  ALTER COLUMN size SET DEFAULT 8,
                  ALTER COLUMN tags SET DEFAULT '{x}',
                  ALTER COLUMN marks SET DEFAULT '{"y": "1"}',
                  ALTER COLUMN created_at SET DEFAULT '2001-02-03Z'
                """
            );

            return harness;
        }

        await harness.ExecuteAsync("DROP TABLE \"table_defaults.memo\"");

        await harness.ExecuteAsync(
            """
            CREATE TABLE "table_defaults.memo" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              "what" TEXT NOT NULL,
              "kind" TEXT NOT NULL DEFAULT 'table',
              "mood" TEXT DEFAULT 'warm',
              "size" INTEGER NOT NULL DEFAULT 8,
              "tags" TEXT NOT NULL DEFAULT '["x"]',
              "marks" TEXT NOT NULL DEFAULT '{"y":"1"}',
              "created_at" TEXT NOT NULL DEFAULT '2001-02-03 00:00:00.000000',
              "version" INTEGER NOT NULL,
              UNIQUE ("kind", "what"))
            """
        );

        return harness;
    }
}
