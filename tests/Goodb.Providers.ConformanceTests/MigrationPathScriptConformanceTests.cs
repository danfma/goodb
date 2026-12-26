using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Provider.PostgreSql;
using Goodb.Testing.PostgreSql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece G: over a path, the script that <c>psql</c> runs, in two parts with <c>--to</c> and <c>--from</c>, leaves
/// the database and the history that <c>apply</c> leaves.
/// </summary>
public sealed class MigrationPathScriptConformanceTests
{
    private const int PathsInAPart = 10;

    [Test]
    [NotInParallel(nameof(MigrationPathConformanceTests))]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task A_script_does_what_apply_does(int part)
    {
        var failures = new List<string>();

        for (var i = 0; i < PathsInAPart && failures.Count < 3; i++)
        {
            var seed = (part * PathsInAPart) + i;
            var path = MigrationPath.Of(seed);

            if (await DifferenceAsync(path) is { } difference)
            {
                failures.Add($"seed {seed}: {difference}\n{string.Join("\n----\n", path.Texts)}");
            }
        }

        await Assert.That(string.Join("\n\n", failures)).IsEqualTo(string.Empty);
    }

    private static async Task<string?> DifferenceAsync(MigrationPath path)
    {
        var sequence = path.Directory.Sequence;
        var middle = sequence.Migrations.Count / 2;

        await using var applied = await PostgresDatabase.CreateAsync();
        await using var source = GoodbPostgres.CreateDataSource(applied.ConnectionString);

        var report = await new MigrationApplier(
            PostgreSqlMigrationDatabase.Instance,
            source,
            "1"
        ).ApplyAsync(HandMadeMigrations.Of(sequence), allowDestructive: true);

        await using var scripted = await PostgresDatabase.CreateAsync();

        var parts = new[]
        {
            MigrationScript.Write(
                PostgreSqlMigrationDatabase.Instance,
                sequence,
                "1",
                to: middle,
                allowDestructive: true
            ),
            MigrationScript.Write(
                PostgreSqlMigrationDatabase.Instance,
                sequence,
                "1",
                from: middle + 1,
                allowDestructive: true
            ),
        };

        foreach (var part in parts)
        {
            var errors = await scripted.RunWithPsqlAsync(part.Script!);

            if (errors.Contains("ERROR", StringComparison.Ordinal))
            {
                return errors;
            }
        }

        var expected = await ToldAsync(applied.ConnectionString);
        var actual = await ToldAsync(scripted.ConnectionString);

        return report.Refusal is null && expected.SequenceEqual(actual)
            ? null
            : report.Refusal?.Message
                ?? string.Join('\n', expected.Except(actual).Concat(actual.Except(expected)));
    }

    // The catalog, and what the history says ran.
    private static async Task<IReadOnlyList<string>> ToldAsync(string connectionString)
    {
        var lines = new List<string>(
            await DatabaseCatalog.OfChangedPostgreSqlAsync(connectionString)
        );

        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();

        command.CommandText =
            "SELECT name || ' ' || hash || ' ' || position || ' ' || sql FROM goodb.migration_history ORDER BY position";

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return lines;
    }
}
