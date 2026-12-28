using Goodb.Migrations.Applying;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 063: <c>adopt @index(…)</c> takes an index that the database has, and runs nothing.</summary>
public sealed class AdoptedIndexConformanceTests
{
    private const string Created =
        "create module shop; create entity Sale { id: Int @primary; at: Int; code: String; deleted: Int; "
        + "tags: List<String>; }";

    private const string Adopted = """
        alter entity Sale {
          adopt @index(at desc, code);
          adopt @unique(code, where: deleted == 0, name: "live_code");
          adopt @postgres::index(tags, using: "gin");
        }
        """;

    private const string ByHand =
        "CREATE INDEX sale_at_code_idx ON shop.sale (at DESC, code); "
        + "CREATE UNIQUE INDEX live_code ON shop.sale (code) WHERE (deleted = 0); "
        + "CREATE INDEX sale_tags_idx ON shop.sale USING gin (tags)";

    private const string SqliteByHand =
        "CREATE INDEX \"shop.sale_at_code_idx\" ON \"shop.sale\" (at DESC, code); "
        + "CREATE UNIQUE INDEX live_code ON \"shop.sale\" (code) WHERE deleted = 0";

    private const string Added = "alter entity Sale { add @index(code, name: \"by_code\"); }";

    private const string WithAdoption =
        "alter entity Sale { add note: String?; adopt @index(at, name: \"by_at\"); }";

    [Test]
    public async Task PostgreSql_records_the_indexes_that_it_has()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);
        await database.ExecuteAsync(ByHand);

        var report = await ApplyAsync(database, Created, Adopted);
        var status = await IndexDrift.StatusAsync(database, Created, Adopted);

        await Assert.That(report.Refusal?.Message).IsNull();
        await Assert.That(report.Applied).Contains("0002_m2");
        await Assert.That(report.Notes).IsEmpty();
        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);

        await Assert
            .That(
                (
                    await database.RowsAsync(
                        "SELECT sql FROM goodb.migration_history WHERE position = 2"
                    )
                ).Single()
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Sqlite_records_the_indexes_that_it_has()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Created);
        await database.ExecuteAsync(SqliteByHand);

        await database.AppliesAsync(Created, Adopted);

        var status = await IndexDrift.StatusAsync(database, Created, Adopted);

        await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That((await database.RecordedSqlAsync())[1]).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task PostgreSql_refuses_before_anything_runs_what_it_does_not_have_as_said()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await ApplyAsync(database, Created);

        var missing = await ApplyAsync(database, Created, WithAdoption);
        await database.ExecuteAsync("CREATE UNIQUE INDEX by_at ON shop.sale (code)");
        var other = await ApplyAsync(database, Created, WithAdoption);

        await Assert.That(missing.Refusal?.Code).IsEqualTo("ORM575");

        await Assert
            .That(missing.Refusal?.Message)
            .Contains(
                "0002_m2.goml(1): \"shop\".\"sale\" does not have the index \"by_at\": there is no such index."
            );

        await Assert
            .That(other.Refusal?.Message)
            .Contains(
                "it is unique, and the declared one is not; its key is (code), and not (at)."
            );

        await Assert
            .That(
                (
                    await database.RowsAsync(
                        "SELECT count(*) FROM information_schema.columns WHERE table_name = 'sale' "
                            + "AND column_name = 'note'"
                    )
                ).Single()
            )
            .IsEqualTo("0");

        await Assert.That((await database.RecordedAsync()).Count).IsEqualTo(1);
    }

    [Test]
    public async Task Sqlite_refuses_before_anything_runs_what_it_does_not_have_as_said()
    {
        await using var database = SqliteAppliedDatabase.Create();
        await database.AppliesAsync(Created);
        var before = await database.EverythingAsync();

        var missing = await database.ApplyAsync(Created, WithAdoption);

        await Assert.That(missing.Refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(missing.Refusal?.Message).Contains("there is no such index");
        await Assert.That(await database.EverythingAsync()).IsEquivalentTo(before);

        await database.ExecuteAsync("CREATE INDEX by_at ON \"shop.sale\" (code)");

        await Assert
            .That((await database.ApplyAsync(Created, WithAdoption)).Refusal?.Message)
            .Contains("its key is (code), and not (at)");
    }

    [Test]
    public async Task An_index_with_a_condition_is_adopted_with_word_that_it_was_not_compared()
    {
        var directory = Directory(Created, Adopted);

        var notes = string.Join('\n', directory.Sequence.Migrations[1].Notes);

        await Assert
            .That(notes)
            .Contains("the condition of the adopted index \"live_code\" is not compared");

        await Assert
            .That(notes)
            .Contains(
                "the operator classes and collations of the adopted unique index \"live_code\" are not compared"
            );
    }

    [Test]
    public async Task The_error_of_an_index_that_is_there_says_that_adopt_exists()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, Created);
        await sqlite.AppliesAsync(Created);
        await database.ExecuteAsync("CREATE INDEX by_code ON shop.sale (code)");
        await sqlite.ExecuteAsync("CREATE INDEX by_code ON \"shop.sale\" (code)");

        var refused = await ApplyAsync(database, Created, Added);
        var sqliteRefused = await sqlite.ApplyAsync(Created, Added);

        await Assert.That(refused.Refusal?.Message).Contains("42P07");
        await Assert.That(refused.Refusal?.Message).Contains("'adopt' in place of 'add'");
        await Assert.That(sqliteRefused.Refusal?.Message).Contains("'adopt' in place of 'add'");
    }

    [Test]
    public async Task Declare_takes_no_adopted_index()
    {
        var directory = Directory(
            Created,
            "declare { alter entity Sale { adopt @index(at); } } run { sql { SELECT 1; } }"
        );

        await Assert
            .That(directory.Sequence.Migrations[1].Unwritable?.Message)
            .Contains("'declare' looks for no index");
    }

    // 063 + 078: adopting a partial index whose condition uses '??' works on both databases.
    [Test]
    public async Task An_index_whose_condition_uses_coalesce_is_adopted_on_both_databases()
    {
        const string created =
            "create module shop; create entity Sale { id: Int @primary; code: String; level: Int?; fallback: Int?; }";

        const string adopted =
            "module shop; alter entity Sale { adopt @unique(code, where: (level ?? fallback ?? 0) > 0, name: \"live_level\"); }";

        await using var database = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();
        await ApplyAsync(database, created);
        await sqlite.AppliesAsync(created);

        await database.ExecuteAsync(
            "CREATE UNIQUE INDEX live_level ON shop.sale (code) WHERE (COALESCE(level, fallback, 0) > 0)"
        );

        await sqlite.ExecuteAsync(
            "CREATE UNIQUE INDEX live_level ON \"shop.sale\" (code) WHERE COALESCE(level, fallback, 0) > 0"
        );

        var pgReport = await ApplyAsync(database, created, adopted);
        var sqReport = await sqlite.ApplyAsync(created, adopted);
        var pgStatus = await IndexDrift.StatusAsync(database, created, adopted);
        var sqStatus = await IndexDrift.StatusAsync(sqlite, created, adopted);

        await Assert.That(pgReport.Refusal?.Message).IsNull();
        await Assert.That(sqReport.Refusal?.Message).IsNull();
        await Assert.That(pgStatus.Standing).IsEqualTo(Standing.UpToDate);
        await Assert.That(sqStatus.Standing).IsEqualTo(Standing.UpToDate);
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts)
        );
}
