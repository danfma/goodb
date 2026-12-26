using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece G, the proof: along random paths, several modules and several files, each file applies over empty tables
/// and over rows that do not refuse it, the catalog is then that of the schema of the last state with what is kept, the
/// values that no statement touches stay, and each reference points where it did.
/// </summary>
public sealed class MigrationPathConformanceTests
{
    // Two hundred paths in all, and one part at a time: each path makes two databases, and the parts beside the rest
    // of the tests take more memory than a machine of 8 GB has.
    private const int PathsInAPart = 25;

    // A column of the test alone, which tells a row from another through every change of its table.
    private const string Row = "goodb_row";

    [Test]
    [NotInParallel(nameof(MigrationPathConformanceTests))]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    public async Task Every_file_of_a_path_applies_and_gives_its_schema(int part)
    {
        var failures = new List<string>();
        var files = 0;

        for (var i = 0; i < PathsInAPart && failures.Count < 3; i++)
        {
            var seed = (part * PathsInAPart) + i;

            var texts = string.Empty;

            try
            {
                var path = MigrationPath.Of(seed);
                texts = string.Join("\n----\n", path.Texts);
                files += path.Texts.Count;

                if (await FailureOfAsync(path) is { } failure)
                {
                    failures.Add($"seed {seed}: {failure}\n{texts}");
                }
            }
            catch (Exception exception)
            {
                failures.Add($"seed {seed}: {exception}\n{texts}");
            }
        }

        await Assert.That(string.Join("\n\n", failures)).IsEqualTo(string.Empty);
        await Assert.That(files).IsGreaterThan(PathsInAPart * 3);
    }

    private static async Task<string?> FailureOfAsync(MigrationPath path)
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var applier = new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            database.DataSource,
            "1"
        );

        var migrations = path.Directory.Sequence.Migrations;

        for (var i = 0; i < migrations.Count; i++)
        {
            var sequence = MigrationSequence.Of([.. migrations.Take(i + 1)]);
            var before = i == 0 ? [] : path.Tables[i - 1];
            var values = await ValuesAsync(database, before);
            var report = await applier.ApplyAsync(
                HandMadeMigrations.Of(sequence),
                allowDestructive: true
            );

            if (report.Refusal is { Code: "ORM244" })
            {
                // The rows refuse, which is as it should be; over empty tables nothing does.
                await EmptyAsync(database, before);
                values = [];
                report = await applier.ApplyAsync(
                    HandMadeMigrations.Of(sequence),
                    allowDestructive: true
                );
            }

            if (report.Refusal is { } refusal)
            {
                return $"file {i + 1} is refused: {refusal.Message}";
            }

            var now = path.Tables[i];

            await TellRowsApartAsync(database, now);

            if (Lost(values, await ValuesAsync(database, now)) is { } lost)
            {
                return $"after file {i + 1}: {lost}";
            }

            await FillAsync(database, now);
        }

        var final = path.Directory.InFileOrder.Replay.Final;

        // The column of the rows goes before the catalog is compared.
        await database.ExecuteAsync(
            "DO $$ DECLARE t record; BEGIN FOR t IN SELECT table_schema, table_name FROM information_schema.columns "
                + $"WHERE column_name = '{Row}' LOOP "
                + $"EXECUTE format('ALTER TABLE %I.%I DROP COLUMN {Row}', t.table_schema, t.table_name); END LOOP; END $$"
        );

        await database.ExecuteAsync($"DROP SEQUENCE IF EXISTS public.{Row}_numbers");

        await using var created = await CreatedAsync(final);
        var difference = await DifferenceAsync(created, final, database.ConnectionString);

        return difference.Length == 0 ? null : difference;
    }

    // The value of each member of each row, by what the model says they are.
    private static async Task<Dictionary<(object, string, object), string?>> ValuesAsync(
        AppliedDatabase database,
        IReadOnlyList<PathTable> tables
    )
    {
        var values = new Dictionary<(object, string, object), string?>();

        foreach (var table in tables.Where(x => x.Columns.Count > 0))
        {
            var members = table.Columns.ToList();
            var columns = string.Join(", ", members.Select(x => $"\"{x.Value}\"::text"));
            await using var connection = new NpgsqlConnection(database.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT {Row}::text, {columns} FROM {table.Quoted}";
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                for (var i = 0; i < members.Count; i++)
                {
                    values[(table.Entity, reader.GetString(0), members[i].Key)] = reader.IsDBNull(
                        i + 1
                    )
                        ? null
                        : reader.GetString(i + 1);
                }
            }
        }

        return values;
    }

    // Each value of an entity and a member that are still there is what it was; a NULL may have been filled.
    private static string? Lost(
        Dictionary<(object, string, object), string?> before,
        Dictionary<(object, string, object), string?> after
    )
    {
        var entities = after.Keys.Select(x => x.Item1).ToHashSet();
        var members = after.Keys.Select(x => x.Item3).ToHashSet();

        var changed = before
            .Where(x => x.Value is not null)
            .Where(x => entities.Contains(x.Key.Item1) && members.Contains(x.Key.Item3))
            .Where(x => after.GetValueOrDefault(x.Key) != x.Value)
            .Select(x =>
                $"row {x.Key.Item2} had {x.Value} and has {after.GetValueOrDefault(x.Key) ?? "nothing"}"
            )
            .ToList();

        return changed.Count == 0 ? null : string.Join("; ", changed.Take(3));
    }

    private static async Task EmptyAsync(AppliedDatabase database, IReadOnlyList<PathTable> tables)
    {
        if (tables.Count > 0)
        {
            await database.ExecuteAsync(
                "TRUNCATE " + string.Join(", ", tables.Select(x => x.Quoted))
            );
        }
    }

    private static async Task TellRowsApartAsync(
        AppliedDatabase database,
        IReadOnlyList<PathTable> tables
    )
    {
        // One sequence for all, which no name of a table of a path can collide with.
        await database.ExecuteAsync($"CREATE SEQUENCE IF NOT EXISTS public.{Row}_numbers");

        foreach (var table in tables)
        {
            await database.ExecuteAsync(
                $"ALTER TABLE {table.Quoted} ADD COLUMN IF NOT EXISTS {Row} bigint "
                    + $"DEFAULT nextval('public.{Row}_numbers')"
            );
        }
    }

    // Two rows in every table that takes them: a row that a rule refuses is left out.
    private static async Task FillAsync(AppliedDatabase database, IReadOnlyList<PathTable> tables)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();

        // Again, for the rows that wait for those they refer to.
        for (var round = 0; round < 3; round++)
        {
            foreach (var table in tables)
            {
                var columns = await ColumnsAsync(connection, table);

                foreach (var key in new[] { 1, 2 })
                {
                    var names = string.Join(", ", columns.Select(x => $"\"{x.Name}\""));

                    var written = string.Join(
                        ", ",
                        columns.Select(x =>
                            x.Type == "uuid"
                                ? $"'00000000-0000-0000-0000-00000000000{key}'"
                                : $"'{key}'"
                        )
                    );

                    var insert =
                        columns.Count == 0
                            ? $"INSERT INTO {table.Quoted} DEFAULT VALUES"
                            : $"INSERT INTO {table.Quoted} ({names}) VALUES ({written})";

                    try
                    {
                        if (await CountAsync(connection, table) < 2)
                        {
                            await RunAsync(connection, insert);
                        }
                    }
                    catch (PostgresException)
                    {
                        // A rule of the schema, or a target that is not there yet.
                    }
                }
            }
        }
    }

    private static async Task<List<(string Name, string Type)>> ColumnsAsync(
        NpgsqlConnection connection,
        PathTable table
    )
    {
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT column_name, data_type FROM information_schema.columns "
            + $"WHERE table_schema = '{table.Schema}' AND table_name = '{table.Name}' "
            + $"AND column_name <> '{Row}' AND is_identity = 'NO'";

        await using var reader = await command.ExecuteReaderAsync();
        var columns = new List<(string, string)>();

        while (await reader.ReadAsync())
        {
            columns.Add((reader.GetString(0), reader.GetString(1)));
        }

        return columns;
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, PathTable table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT count(*) FROM {table.Quoted}";

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
