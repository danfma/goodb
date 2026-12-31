using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Migrations written in a test as the texts of a directory, and what a database is to hold after them.</summary>
internal static class LanguageMigrations
{
    /// <summary>The files <c>0001_m1.goml</c>, <c>0002_m2.goml</c>, … with their lock.</summary>
    public static IReadOnlyList<MigrationDirectoryFile> Files(IReadOnlyList<string> texts) =>
        Named([.. texts.Select((x, i) => ($"m{i + 1}", x))]);

    /// <summary>Files of these names, numbered in the order given, with their lock.</summary>
    public static IReadOnlyList<MigrationDirectoryFile> Named(
        params (string Name, string Text)[] migrations
    )
    {
        var files = migrations
            .Select(
                (x, i) => new MigrationDirectoryFile($"migrations/{i + 1:D4}_{x.Name}.goml", x.Text)
            )
            .ToList();

        var lines = migrations.Select(x => $"{x.Name} {MigrationHash.Of(x.Text).Value} 1\n");

        files.Add(
            new MigrationDirectoryFile(
                "migrations/migrations.lock",
                "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
            )
        );

        return files;
    }

    public static PreparedDirectory Directory(params string[] texts) => Read(Files(texts));

    public static PreparedDirectory Directory(params (string Name, string Text)[] migrations) =>
        Read(Named(migrations));

    public static PreparedDirectory SqliteDirectory(params string[] texts) =>
        Read(Files(texts), SqliteMigrationDatabase.Instance);

    public static PreparedDirectory SqliteDirectory(
        params (string Name, string Text)[] migrations
    ) => Read(Named(migrations), SqliteMigrationDatabase.Instance);

    private static PreparedDirectory Read(IReadOnlyList<MigrationDirectoryFile> files) =>
        Read(files, PostgreSqlMigrationDatabase.Instance);

    private static PreparedDirectory Read(
        IReadOnlyList<MigrationDirectoryFile> files,
        IMigrationDatabase database
    )
    {
        var reading = ReadableDirectory.From(files);

        return reading.Directory is { } directory
            ? PreparedDirectory.Of(directory, database)
            : throw new InvalidOperationException(
                string.Join(
                    '\n',
                    reading.Diagnostics.Select(x =>
                        $"{x.Descriptor.Id} {x.Location?.FilePath}({x.Location?.LineSpan.Start.Line + 1}): {x.Message}"
                    )
                )
            );
    }

    /// <summary>
    /// What differs between a database that the migrations made and one that is made at once of the schema they give,
    /// but for what is kept: nothing when the two agree.
    /// </summary>
    public static async Task<string> DifferenceAsync(
        ChangedDatabase created,
        SchemaState final,
        string connectionString
    )
    {
        var expected = await DatabaseCatalog.OfChangedPostgreSqlAsync(created.ConnectionString);
        var actual = await DatabaseCatalog.OfChangedPostgreSqlAsync(connectionString);
        var kept = KeptThings.Of(final);

        var extra = actual
            .Except(expected)
            .Where(x => !IsOfTheHistory(x) && !kept.Holds(x) && !IsLeftSchema(x, actual, kept))
            .Select(x => "has " + x);

        return string.Join('\n', extra.Concat(expected.Except(actual).Select(x => "lacks " + x)));
    }

    /// <summary>A database made at once of the live part of a state.</summary>
    public static async Task<ChangedDatabase> CreatedAsync(SchemaState state) =>
        await ChangedDatabase.CreateAsync(
            LoweredSchema.From(
                DatabaseLowering.Lower(
                    [.. state.Modules.Select(WithoutExternalViews)],
                    NamingConvention.SnakeCase
                )
            )
        );

    // What another project makes as a view is no table of this one.
    private static SchemaModel WithoutExternalViews(SchemaModel module) =>
        module with
        {
            Entities = new EquatableArray<EntityModel>([
                .. module.Entities.Where(x => !x.IsExternalView),
            ]),
        };

    private static bool IsOfTheHistory(string line) =>
        line.Contains("migration_history", StringComparison.Ordinal) || line == "schema goodb";

    // A schema that a move of its tables, or a module without entities, leaves with nothing in it but what is kept.
    private static bool IsLeftSchema(string line, IReadOnlyList<string> catalog, KeptThings kept) =>
        line.StartsWith("schema ", StringComparison.Ordinal)
        && catalog
            .Where(x =>
                x.StartsWith($"column {line["schema ".Length..]}.", StringComparison.Ordinal)
            )
            .All(kept.Holds);

    // What is in a database and in no schema: kept tables, columns and the 'unique' over a kept column.
    private sealed class KeptThings(
        IReadOnlyList<string> tables,
        IReadOnlyList<(string Table, string Column, IReadOnlyList<string> Uniques)> columns
    )
    {
        public static KeptThings Of(SchemaState state)
        {
            var convention = NamingConvention.SnakeCase;
            var tables = Migrations.Translation.PhysicalLowering.TablesOf(
                state,
                [],
                convention,
                earlier: []
            );
            var kept = state.Entities.Select(x => x.Id).ToHashSet();

            var columns = tables.SelectMany(table =>
                state
                    .Columns.Where(x =>
                        x.Module == table.Module
                        && table.Columns.Any(c =>
                            c.Member == x.Member && c.Definition.Name == x.Column
                        )
                        && NameOf(table) == $"{x.Module}.{x.Entity}"
                    )
                    .Select(x =>
                        (
                            $"{table.Table.Schema}.{table.Table.Name}",
                            x.Column,
                            (IReadOnlyList<string>)[.. x.Uniques]
                        )
                    )
            );

            return new KeptThings(
                [
                    .. tables
                        .Where(x => kept.Contains(x.Id))
                        .Select(x => $"{x.Table.Schema}.{x.Table.Name}"),
                ],
                [.. columns]
            );

            string NameOf(PhysicalTable table) =>
                state.Identities.FirstOrDefault(x => x.Id == table.Id) is { } live
                    ? $"{live.Module}.{live.Entity}"
                    : state
                        .Entities.Where(x => x.Id == table.Id)
                        .Select(x => $"{x.Module}.{x.Entity.Name}")
                        .First();
        }

        public bool Holds(string line)
        {
            var words = line.Split(' ');
            var table = words.Length > 1 ? words[1] : "";

            return tables.Contains(table)
                || columns.Any(x =>
                    x.Table == table
                    && (
                        (words[0] == "column" && words[2] == x.Column)
                        || x.Uniques.Any(u =>
                            words.Contains(u)
                            || line.Contains($" INDEX {u} ", StringComparison.Ordinal)
                        )
                    )
                );
        }
    }
}
