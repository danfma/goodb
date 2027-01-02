using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 124: what a check that calls a function of a text takes and refuses, on both databases.</summary>
public sealed class FunctionInCheckConformanceTests
{
    private const string Member = "s: String?";

    private const string External = """
        entity Item {
          id: Int @primary
          s: String
          k: String @postgres::column_type("varchar(9)")
        }
        """;

    private const string Every = """
        entity Item {
          id: Int @primary
          s: String @check(trim(s) == s && contains(s, "_"), name: "item_s")
          k: String @postgres::column_type("varchar(9)") @check(starts_with(k, "a"), name: "item_k")
        }
        """;

    [Test]
    // 'lower' and 'upper' of SQLite change the letters of ASCII alone, so one that is not is left out of these rows.
    [Arguments(Member, "lower(s) == s", "'abc 1é', '', NULL", "'aBc', 'éA'")]
    [Arguments(Member, "upper(s) == s", "'ABC 1É', ''", "'AbC', 'Éa'")]
    [Arguments(Member, "length(s) == 3", "'abc', 'açé', '日本語', NULL", "'ab', 'abcd', 'çé', ''")]
    [Arguments(Member, "trim(s) == s", "'a b', '', 'é'", "' a', 'a ', ' ', 'é\u00a0', '\ta'")]
    [Arguments(Member, "length(trim(s)) > 0", "' a '", "'', '  ', '\u2003'")]
    [Arguments(Member, "contains(s, \"%\")", "'%', 'a%b'", "'ab', '', '_'")]
    [Arguments(Member, "contains(s, \"a_c\")", "'xa_cx'", "'abc', 'A_C'")]
    [Arguments(Member, "contains(s, \"ção\")", "'ação', 'ção'", "'acao', 'AÇÃO'")]
    [Arguments(Member, "starts_with(s, \"a_\")", "'a_', 'a_b'", "'ab', 'xa_', 'A_', '', 'a'")]
    [Arguments(Member, "starts_with(s, \"%\")", "'%a'", "'a%', 'a'")]
    [Arguments(Member, "starts_with(s, \"é\")", "'éa'", "'ea', 'aé'")]
    [Arguments(
        Member,
        "ends_with(s, \"_c\")",
        "'_c', 'a_c', '_c_c'",
        "'bc', 'abc', '_cx', '_C', '', 'c'"
    )]
    [Arguments(Member, "ends_with(s, \"%\")", "'a%'", "'%a', 'a'")]
    [Arguments(Member, "ends_with(s, \"ção\")", "'ação', 'ção'", "'acao', 'ão', 'çãoa'")]
    [Arguments(Member, "ends_with(s, \"\")", "'', 'a'", "")]
    [Arguments(Member, "!ends_with(s, \"abc\")", "'bc', '', 'c', NULL", "'abc', 'xabc'")]
    [Arguments(Member, "s is null || length(s) > 1", "NULL, 'ab'", "'a'")]
    [Arguments("s: Code?", "length(s) > 1", "'ab', NULL", "'a', 'AB'")]
    [Arguments(
        "s: String? @postgres::column_type(\"varchar(9)\")",
        "ends_with(s, \"b\") && trim(s) == s",
        "'ab'",
        "'a', ' ab'"
    )]
    [Arguments(
        "s: String? @postgres::column_type(\"d.mood\")",
        "starts_with(s, \"h\") && length(s) > 3 && lower(s) == s",
        "'happy'",
        "'sad', 'hum'"
    )]
    public async Task A_row_is_taken_or_refused(
        string member,
        string condition,
        string taken,
        string refused
    )
    {
        using var project = new AuthoredProject();

        var schema =
            "module moved\nscalar Code extending String @check(lower(s) == s, name: \"item_s_low\")\n"
            + $"entity Item {{ id: Int @primary; {member} @check({condition}, name: \"item_s_of\") }}";

        project.Create(schema);

        await Assert.That(project.Create(schema)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();

        await databases.PostgreSql.ExecuteAsync(
            "CREATE SCHEMA d; CREATE TYPE d.mood AS ENUM ('happy', 'sad', 'hum')"
        );

        await databases.ApplyAsync(project);
        var id = 0;

        foreach (var value in Values(taken))
        {
            await databases.TakesAsync($"INSERT INTO ITEM VALUES ({++id}, {value})");
        }

        foreach (var value in Values(refused))
        {
            await databases.RefusesAsync("item_s", $"INSERT INTO ITEM VALUES ({++id}, {value})");
        }
    }

    // A function of a text and a duration (126) in the checks of one entity.
    [Test]
    public async Task A_function_of_a_text_and_a_duration_hold_one_row()
    {
        using var project = new AuthoredProject();

        const string Schema = """
            module moved
            entity Item {
              id: Int @primary
              code: String @check(trim(code) == code, name: "item_code")
              starts: DateTime
              until: DateTime @check(until > starts + seconds(30), name: "item_lasts")

              rules { check(length(trim(code)) > 0 && until > starts + minutes(5), name: "item_open") }
            }
            """;

        project.Create(Schema);

        await Assert.That(project.Create(Schema)).IsEqualTo(string.Empty);

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        // Open through the provider so SQLite has 'goodb_add_seconds' registered.
        await using var sqlite = await databases.Sqlite.DataSource.OpenAsync();

        const string Starts = "'2026-03-01 12:00:00.000000'";

        await TakesWithDurationsAsync(
            databases,
            sqlite,
            $"INSERT INTO ITEM VALUES (1, 'a', {Starts}, '2026-03-01 12:05:00.000001')"
        );

        await RefusesWithDurationsAsync(
            databases,
            sqlite,
            "item_open",
            $"INSERT INTO ITEM VALUES (2, 'a', {Starts}, '2026-03-01 12:05:00.000000')"
        );

        await RefusesWithDurationsAsync(
            databases,
            sqlite,
            "item_open",
            $"INSERT INTO ITEM VALUES (3, '', {Starts}, '2026-03-01 13:00:00.000000')"
        );

        await RefusesWithDurationsAsync(
            databases,
            sqlite,
            "item_code",
            $"INSERT INTO ITEM VALUES (4, ' a', {Starts}, '2026-03-01 13:00:00.000000')"
        );
    }

    // 'length' of a 'Bytes' counts bytes, as in a query.
    [Test]
    public async Task The_bytes_of_a_value_are_counted()
    {
        using var project = new AuthoredProject();

        project.Create(
            "module moved\nentity Item { id: Int @primary; s: Bytes @check(length(s) == 2, name: \"item_s\") }"
        );

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        await databases.PostgreSql.ExecuteAsync("INSERT INTO moved.item VALUES (1, '\\xc3a7')");
        await databases.Sqlite.ExecuteAsync("INSERT INTO \"moved.item\" VALUES (1, X'C3A7')");

        await Assert
            .That(async () =>
                await databases.PostgreSql.ExecuteAsync(
                    "INSERT INTO moved.item VALUES (2, '\\xc3')"
                )
            )
            .Throws<Npgsql.PostgresException>()
            .And.HasMessageContaining("item_s");

        await Assert
            .That(async () =>
                await databases.Sqlite.ExecuteAsync("INSERT INTO \"moved.item\" VALUES (2, X'C3')")
            )
            .Throws<Microsoft.Data.Sqlite.SqliteException>()
            .And.HasMessageContaining("item_s");
    }

    // As in a query and in an index: PostgreSQL follows the rules of its locale, and SQLite leaves the letter.
    [Test]
    public async Task A_letter_that_is_not_of_ASCII_changes_its_case_on_PostgreSQL_alone()
    {
        using var project = new AuthoredProject();

        project.Create(
            "module moved\nentity Item { id: Int @primary; s: String @check(lower(s) == s, name: \"item_s\") }"
        );

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(project);

        await databases.PostgreSqlAloneRefusesAsync("item_s", "INSERT INTO ITEM VALUES (1, 'É')");
    }

    // PostgreSQL gives 'btrim(s, …)' and '(k)::text' back, and the migrations are not told that the check differs.
    [Test]
    [Arguments("create")]
    [Arguments("adopt")]
    public async Task What_the_database_gives_back_is_the_check_that_was_declared(string verb)
    {
        string[] files =
            verb == "create"
                ? [$"create module moved\ncreate {Every}"]
                : [$"create module moved\nexternal {External}", $"module moved\nadopt {Every}"];

        await using var databases = await BothAsync.CreateAsync();

        if (verb == "adopt")
        {
            await CreateByOtherMeansAsync(databases);
        }

        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        foreach (
            var status in new[]
            {
                await IndexDrift.StatusAsync(databases.PostgreSql, files),
                await IndexDrift.StatusAsync(databases.Sqlite, files),
            }
        )
        {
            await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(status.Divergences).IsEmpty();
        }

        await databases.TakesAsync("INSERT INTO ITEM VALUES (1, 'ab_', 'ab')");
        await databases.RefusesAsync("item_s", "INSERT INTO ITEM VALUES (2, 'ab', 'ab')");
        await databases.RefusesAsync("item_k", "INSERT INTO ITEM VALUES (3, 'ab_', 'b')");
    }

    [Test]
    public async Task A_baseline_takes_a_table_that_has_the_checks()
    {
        string[] files = [$"create module moved\ncreate {Every}"];
        await using var databases = await BothAsync.CreateAsync();
        await CreateByOtherMeansAsync(databases);

        var postgres = await new MigrationRecorder(
            Directory(files),
            databases.PostgreSql.DataSource,
            "1"
        ).BaselineAsync();

        var sqlite = await new MigrationRecorder(
            SqliteDirectory(files),
            databases.Sqlite.DataSource,
            "1"
        ).BaselineAsync();

        foreach (var report in new[] { postgres, sqlite })
        {
            await Assert.That(report.Refusal?.Message).IsNull();
            await Assert.That(string.Join('\n', report.Notes)).IsEqualTo(string.Empty);
        }
    }

    // SQLite builds the table again, with the check over the new name of the column.
    [Test]
    public async Task A_renamed_member_is_renamed_in_the_call()
    {
        string[] files =
        [
            $"create module moved\ncreate {Every}",
            "module moved; alter entity Item { rename s to t; alter id: Int @primary @check(id > 0) }",
        ];

        await using var databases = await BothAsync.CreateAsync();
        await databases.ApplyAsync(Directory(files), SqliteDirectory(files));

        await databases.TakesAsync("INSERT INTO ITEM (id, t, k) VALUES (1, 'ab_', 'ab')");

        await databases.RefusesAsync(
            "item_s",
            "INSERT INTO ITEM (id, t, k) VALUES (2, 'ab', 'abc')"
        );
    }

    private static async Task CreateByOtherMeansAsync(BothAsync databases)
    {
        await databases.PostgreSql.ExecuteAsync(
            "CREATE SCHEMA moved; CREATE TABLE moved.item (id integer CONSTRAINT item_pkey PRIMARY KEY, "
                + "s text NOT NULL CONSTRAINT item_s CHECK (btrim(s) = s AND strpos(s, '_') > 0), "
                + "k varchar(9) NOT NULL CONSTRAINT item_k CHECK (starts_with(k, 'a')))"
        );

        await databases.Sqlite.ExecuteAsync(
            "CREATE TABLE \"moved.item\" (id INTEGER NOT NULL CONSTRAINT item_pkey PRIMARY KEY, "
                + "s TEXT NOT NULL CONSTRAINT item_s CHECK (trim(s) = s AND instr(s, '_') > 0), "
                + "k TEXT NOT NULL CONSTRAINT item_k CHECK (instr(k, 'a') = 1))"
        );
    }

    private static async Task TakesWithDurationsAsync(
        BothAsync databases,
        IDbSession sqlite,
        string statement
    )
    {
        await databases.PostgreSql.ExecuteAsync(
            statement.Replace("ITEM", "moved.item", StringComparison.Ordinal)
        );

        await sqlite.ExecuteAsync(
            new AdmittedStatement(
                new SqlStatement(
                    statement.Replace("ITEM", "\"moved.item\"", StringComparison.Ordinal)
                )
            )
        );
    }

    private static async Task RefusesWithDurationsAsync(
        BothAsync databases,
        IDbSession sqlite,
        string constraint,
        string statement
    )
    {
        await Assert
            .That(async () =>
                await databases.PostgreSql.ExecuteAsync(
                    statement.Replace("ITEM", "moved.item", StringComparison.Ordinal)
                )
            )
            .Throws<Npgsql.PostgresException>()
            .And.HasMessageContaining(constraint);

        await Assert
            .That(async () =>
                await sqlite.ExecuteAsync(
                    new AdmittedStatement(
                        new SqlStatement(
                            statement.Replace("ITEM", "\"moved.item\"", StringComparison.Ordinal)
                        )
                    )
                )
            )
            .Throws<Microsoft.Data.Sqlite.SqliteException>()
            .And.HasMessageContaining(constraint);
    }

    private static string[] Values(string listed) => listed.Length == 0 ? [] : listed.Split(", ");
}
