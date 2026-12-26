using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.Migrations.Tests.Authoring;
using Goodb.Migrations.Translation;
using Goodb.Provider.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using Goodb.Testing.PostgreSql;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>How a chain ended: what failed, or null, and what it went through.</summary>
internal sealed record ChainOutcome(string? Failure, int Applied, int Completed, bool IsWarned);

/// <summary>
/// Migrations of <c>create</c> over random changes of a schema, each applied to a database whose tables hold rows.
/// </summary>
internal sealed partial class Chain : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("goodb-chain-").FullName;

    /// <param name="steps">The schemas, each as the files of a project, in the order of the chain.</param>
    public async Task<ChainOutcome> RunAsync(
        IReadOnlyList<IReadOnlyList<(string Path, string Text)>> steps
    )
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var source = GoodbPostgres.CreateDataSource(database.ConnectionString);
        await using var rows = await ChainDatabase.OpenAsync(database.ConnectionString);

        var author = new MigrationAuthor(new AuthoredDirectory(_directory));
        var state = SchemaState.Empty;
        List<SchemaSource>? matched = null;
        var applied = 0;
        var completed = 0;

        foreach (var files in steps)
        {
            var sources = files
                .Select(x => new SchemaSource(x.Path, x.Text, "snake_case"))
                .ToList();
            var project = DeclaredSchema.Read(sources, NamingConvention.SnakeCase);

            if (project.HasErrors)
            {
                continue;
            }

            var known = Migrations();
            author.Create(new MigrationRequest(sources));

            if (Migrations().Except(known).SingleOrDefault() is not { } file)
            {
                continue;
            }

            await ChainRows.WriteAsync(rows, Unwritten(state));
            await rows.ExecuteAsync("TRUNCATE zz.exempt");
            var before = await rows.ValuesAsync();
            var tables = await rows.TablesAsync();
            var written = File.ReadAllText(file);

            if (written.Contains("todo", StringComparison.Ordinal))
            {
                completed++;
            }

            var isLeftOut = ChainPerson.Complete(_directory, file, await KeysAsync(rows, state));
            var read = TranslatedDirectory.From(new MigrationDirectory(_directory).Read());

            if (read.Directory is not { } directory)
            {
                return Failed(
                    $"not read: {string.Join(" | ", read.Diagnostics.Select(x => x.Message))}"
                );
            }

            var report = await new MigrationApplier(source, "1").ApplyAsync(
                directory.Sequence,
                allowDestructive: true
            );

            if (report.Refusal is { } refusal)
            {
                return IsOfTheRows(refusal, written, File.ReadAllText(file))
                    ? new ChainOutcome(null, applied, completed, IsWarned: true)
                    : Failed($"{refusal.Code}: {refusal.Message}");
            }

            applied++;
            var replayed = ReplayedDirectory.Read(
                new MigrationDirectory(_directory).Read(),
                project: null
            );

            if (await LostAsync(rows, before, tables, state, File.ReadAllText(file)) is { } lost)
            {
                return Failed(lost);
            }

            state = replayed.Replay.Final;
            matched = isLeftOut ? null : sources;
        }

        if (applied == 0)
        {
            return new ChainOutcome(null, 0, 0, IsWarned: false);
        }

        await rows.ForgetRowsAsync();

        await using var created = await LanguageMigrations.CreatedAsync(state);
        var difference = await LanguageMigrations.DifferenceAsync(
            created,
            state,
            database.ConnectionString
        );

        if (difference.Length > 0)
        {
            return Failed($"catalogue:\n{difference}");
        }

        // Where nothing was left out, 'create' has nothing left to write.
        if (matched is not null)
        {
            author.Create(new MigrationRequest(matched));

            if (Migrations().Count > applied)
            {
                return Failed("a second create writes a migration");
            }
        }

        return new ChainOutcome(null, applied, completed, IsWarned: false);

        ChainOutcome Failed(string what) =>
            new(
                what
                    + "\n"
                    + string.Concat(
                        Migrations()
                            .Select(x => $"--- {Path.GetFileName(x)}\n{File.ReadAllText(x)}")
                    ),
                applied,
                completed,
                IsWarned: false
            );
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private List<string> Migrations() =>
        Directory
            .EnumerateFiles(_directory, "*.goqm", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .ToList();

    // What no person can help: the rows do not satisfy what 'create' says they may not, or a required unique Bool has
    // more rows than it has values.
    private static bool IsOfTheRows(MigrationRefusal refusal, string written, string completed) =>
        (refusal.Code == "ORM244" && Warning().IsMatch(written))
        || Column().Match(refusal.Message) is { Success: true } column
            && Regex.IsMatch(completed, $@"@unique[^;\n]*\b{column.Groups["name"].Value}: Bool\b");

    [GeneratedRegex("(?:column|has rows with no) \"(?<name>\\w+)\"")]
    private static partial Regex Column();

    // By the name of each entity, the key of one of its rows as a literal of a migration.
    private static async Task<Dictionary<string, string>> KeysAsync(
        ChainDatabase database,
        SchemaState state
    )
    {
        var keys = new Dictionary<string, string>();

        foreach (var table in PhysicalLowering.TablesOf(state, [], NamingConvention.SnakeCase))
        {
            if (
                table.Columns.FirstOrDefault(x => x.Definition.PrimaryKey)
                is not { Definition: var key }
            )
            {
                continue;
            }

            var found = await database.RowsAsync(
                $"SELECT \"{key.Name}\" FROM \"{table.Table.Schema}\".\"{table.Table.Name}\" ORDER BY 1 LIMIT 1"
            );

            if (found.Count > 0)
            {
                var value = found[0][0]!;
                var isText = key.DslType.Name is "String" or "Char" or "Uuid";
                keys[table.Declared.Entity!] = isText ? $"\"{value}\"" : value;
            }
        }

        return keys;
    }

    // Kept tables and kept columns, which no application writes.
    private static HashSet<string> Unwritten(SchemaState state)
    {
        var tables = PhysicalLowering.TablesOf(state, [], NamingConvention.SnakeCase);
        var kept = state.Entities.Select(x => x.Id).ToHashSet();
        var unwritten = tables.Where(x => kept.Contains(x.Id)).Select(Name).ToHashSet();

        foreach (var column in state.Columns)
        {
            var table = tables.First(x => x.Declared.Entity == $"{column.Module}.{column.Entity}");
            unwritten.Add($"{Name(table)}.{column.Column}");
        }

        return unwritten;

        static string Name(PhysicalTable table) =>
            $"\"{table.Table.Schema}\".\"{table.Table.Name}\"";
    }

    // The first value that the migration lost or changed without a 'drop' that names it, or null.
    private static async Task<string?> LostAsync(
        ChainDatabase database,
        IReadOnlyDictionary<ChainCell, string> before,
        IReadOnlyList<ChainTable> tables,
        SchemaState state,
        string migration
    )
    {
        await database.NumberRowsAsync();
        var after = await database.ValuesAsync();
        var now = (await database.TablesAsync()).ToDictionary(x => x.Id);

        var exempt = (await database.RowsAsync("SELECT table_id, column_number FROM zz.exempt"))
            .Select(x =>
                (
                    uint.Parse(x[0]!, CultureInfo.InvariantCulture),
                    int.Parse(x[1]!, CultureInfo.InvariantCulture)
                )
            )
            .ToHashSet();

        var dropped = Dropped()
            .Matches(migration)
            .Select(x => x.Groups["name"].Value.Split('.').Last())
            .ToHashSet();
        var physical = PhysicalLowering.TablesOf(state, [], NamingConvention.SnakeCase);

        foreach (var (cell, value) in before)
        {
            if (exempt.Contains((cell.Table, cell.Column)))
            {
                continue;
            }

            if (after.TryGetValue(cell, out var held) && held == value)
            {
                continue;
            }

            var table = tables.First(x => x.Id == cell.Table);
            var column = table.Columns.FirstOrDefault(x => x.Number == cell.Column);
            var old = physical.FirstOrDefault(x =>
                $"\"{x.Table.Schema}\".\"{x.Table.Name}\"" == table.Name
            );
            var entity = old?.Declared.Entity?.Split('.') ?? [];
            var isTableGone = !now.TryGetValue(cell.Table, out var remaining);

            if (isTableGone && entity.Any(dropped.Contains))
            {
                continue;
            }

            var isColumnGone = remaining?.Columns.All(x => x.Number != cell.Column) == true;
            var member = old
                ?.Columns.FirstOrDefault(x => x.Definition.Name == column?.Name)
                ?.Member;

            if (
                column is not null
                && isColumnGone
                && member is not null
                && dropped.Contains(member)
            )
            {
                continue;
            }

            return $"lost: {table.Name}.{column?.Name ?? "(row)"} row {cell.Row} was '{value}', is '{(held ?? "nothing")}'";
        }

        return null;
    }

    [GeneratedRegex(@"\bdrop\s+(?:entity\s+|module\s+|type\s+)?(?<name>[\w.]+)")]
    private static partial Regex Dropped();

    [GeneratedRegex("may not satisfy|may refer to|may repeat|may not be unique")]
    private static partial Regex Warning();
}
