using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Migrations;
using Goodb.Abstractions.Providers;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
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
    private readonly MigrationAuthor _author;

    private SchemaState _state = SchemaState.Empty;

    // The project of the last migration, while it says all that the schema does.
    private List<SchemaSource>? _matched;

    private int _applied;
    private int _completed;

    public Chain() => _author = new MigrationAuthor(new AuthoredDirectory(_directory));

    /// <param name="steps">The schemas, each as the files of a project, in the order of the chain.</param>
    public async Task<ChainOutcome> RunAsync(
        IReadOnlyList<IReadOnlyList<(string Path, string Text)>> steps
    )
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await using var source = GoodbPostgres.CreateDataSource(database.ConnectionString);
        await using var rows = await ChainDatabase.OpenAsync(database.ConnectionString);

        foreach (var files in steps)
        {
            if (await StepAsync(files, source, rows) is { } ended)
            {
                return ended;
            }
        }

        return await EndAsync(database.ConnectionString, rows);
    }

    // Creates the migration to one schema and applies it over rows; the outcome when the chain ends at it, or null.
    private async Task<ChainOutcome?> StepAsync(
        IReadOnlyList<(string Path, string Text)> files,
        IDataSource source,
        ChainDatabase rows
    )
    {
        if (Created(files) is not { } migration)
        {
            return null;
        }

        await ChainRows.WriteAsync(rows, Unwritten(_state));
        await rows.ExecuteAsync("TRUNCATE zz.exempt");

        var before = await rows.ValuesAsync();
        var tables = await rows.TablesAsync();
        return await ApplyAsync(migration, before, tables, source, rows);
    }

    // The migration that 'create' writes to the schema, or null when it writes none.
    private (List<SchemaSource> Sources, string File)? Created(
        IReadOnlyList<(string Path, string Text)> files
    )
    {
        var sources = files.Select(x => new SchemaSource(x.Path, x.Text, "snake_case")).ToList();

        if (DeclaredSchema.Read(sources, NamingConvention.SnakeCase).HasErrors)
        {
            return null;
        }

        var known = Migrations();
        _author.Create(new MigrationRequest(sources));

        return Migrations().Except(known).SingleOrDefault() is { } file ? (sources, file) : null;
    }

    // Completes the migration and applies it, and holds the rows to what they held before.
    private async Task<ChainOutcome?> ApplyAsync(
        (List<SchemaSource> Sources, string File) migration,
        IReadOnlyDictionary<ChainCell, string> before,
        IReadOnlyList<ChainTable> tables,
        IDataSource source,
        ChainDatabase rows
    )
    {
        var (sources, file) = migration;
        var written = File.ReadAllText(file);

        if (written.Contains("todo", StringComparison.Ordinal))
        {
            _completed++;
        }

        var person = ChainPerson.Complete(
            _directory,
            file,
            await KeysAsync(rows, _state),
            PostgreSqlChainWriter.Instance
        );

        // No person can help: the chain ends as one that a warned refusal ends.
        if (person.HasNoRowToReference)
        {
            return new ChainOutcome(null, _applied, _completed, IsWarned: true);
        }

        var read = ReadableDirectory.From(new MigrationDirectory(_directory).Read());

        if (read.Directory is not { IsUndecided: false } readable)
        {
            var problems = string.Join(" | ", read.Diagnostics.Select(x => x.Message));

            return Failed($"not read: {problems}");
        }

        var directory = PreparedDirectory.Of(readable, PostgreSqlMigrationDatabase.Instance);

        var report = await new MigrationApplier(source, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        if (report.Refusal is { } refusal)
        {
            return IsOfTheRows(refusal, written, File.ReadAllText(file))
                ? new ChainOutcome(null, _applied, _completed, IsWarned: true)
                : Failed($"{refusal.Code}: {refusal.Message}");
        }

        _applied++;

        if (await LostAsync(rows, before, tables, _state, File.ReadAllText(file)) is { } lost)
        {
            return Failed(lost);
        }

        _state = directory.InFileOrder.Replay.Final;
        _matched = person.IsLeftOut ? null : sources;

        return null;
    }

    // What the whole chain gave is held to the database that the schema makes at once.
    private async Task<ChainOutcome> EndAsync(string connectionString, ChainDatabase rows)
    {
        var passed = new ChainOutcome(null, _applied, _completed, IsWarned: false);

        if (_applied == 0)
        {
            return passed;
        }

        await rows.ForgetRowsAsync();

        await using var created = await LanguageMigrations.CreatedAsync(_state);

        var difference = await LanguageMigrations.DifferenceAsync(
            created,
            _state,
            connectionString
        );

        if (difference.Length > 0)
        {
            return Failed($"catalogue:\n{difference}");
        }

        // Where nothing was left out, 'create' has nothing left to write.
        if (_matched is not null)
        {
            _author.Create(new MigrationRequest(_matched));

            if (Migrations().Count > _applied)
            {
                return Failed("a second create writes a migration");
            }
        }

        return passed;
    }

    private ChainOutcome Failed(string what)
    {
        var files = Migrations().Select(x => $"--- {Path.GetFileName(x)}\n{File.ReadAllText(x)}");

        return new ChainOutcome(
            what + "\n" + string.Concat(files),
            _applied,
            _completed,
            IsWarned: false
        );
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private List<string> Migrations() =>
        Directory
            .EnumerateFiles(_directory, "*.goml", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .ToList();

    // What no person can help: the rows do not satisfy what 'create' says they may not, a required unique Bool has more
    // rows than it has values, or there are more rows than combinations of what several required members may hold. The SQL
    // that failed is in the message too, so the error itself is looked for.
    private static bool IsOfTheRows(MigrationRefusal refusal, string written, string completed) =>
        (refusal.Code == "ORM244" && Warning().IsMatch(written))
        || refusal.Message.Contains(
            $"with P0001: {ChainDeclaration.NoValuesLeft}",
            StringComparison.Ordinal
        )
        || Column().Match(refusal.Message) is { Success: true } column
            && completed.Split('\n').Any(x => IsUniqueBool(x, column.Groups["name"].Value));

    // The column has the name of its member, or the one that '@column' gives it.
    private static bool IsUniqueBool(string line, string column) =>
        line.Contains("@unique", StringComparison.Ordinal)
        && Regex.IsMatch(line, @": Bool\b(?!\?)")
        && Regex.IsMatch(line, $@"\b{column}: |@column\(""{column}""\)");

    [GeneratedRegex("(?:with 23502: column|has rows with no) \"(?<name>\\w+)\"")]
    private static partial Regex Column();

    // What one row holds in each column that may be a key, by the identity of its entity and its member: a 'declare' of
    // the migration may make the key of an entity one that is not its key before it.
    private static async Task<Dictionary<string, ChainKey>> KeysAsync(
        ChainDatabase database,
        SchemaState state
    )
    {
        var keys = new Dictionary<string, ChainKey>();

        foreach (
            var table in PhysicalLowering.TablesOf(
                state,
                [],
                NamingConvention.SnakeCase,
                earlier: []
            )
        )
        {
            foreach (var column in table.Columns.Where(x => IsKeyType(x.Definition.DslType.Name)))
            {
                var name = column.Definition.Name;

                var found = await database.RowsAsync(
                    $"SELECT \"{name}\" FROM \"{table.Table.Schema}\".\"{table.Table.Name}\" WHERE \"{name}\" IS NOT NULL ORDER BY 1 LIMIT 1"
                );

                if (found.Count > 0)
                {
                    keys[$"{table.Id}.{column.Member}"] = new ChainKey(
                        column.Definition.DslType.Name,
                        found[0][0]!
                    );
                }
            }
        }

        return keys;
    }

    private static bool IsKeyType(string type) =>
        type is "Byte" or "Short" or "Int" or "Long" or "String" or "Char" or "Uuid";

    // Kept tables and kept columns, which no application writes.
    private static HashSet<string> Unwritten(SchemaState state)
    {
        var tables = PhysicalLowering.TablesOf(state, [], NamingConvention.SnakeCase, earlier: []);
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

        var physical = PhysicalLowering.TablesOf(
            state,
            [],
            NamingConvention.SnakeCase,
            earlier: []
        );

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
