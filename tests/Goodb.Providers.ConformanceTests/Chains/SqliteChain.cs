using System.Globalization;
using System.Text.RegularExpressions;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.Migrations.Tests.Authoring;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using Microsoft.Data.Sqlite;

namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>A value that was in a row, by the identity of its entity, the number of its row and its member.</summary>
internal readonly record struct SqliteCell(int Table, long Row, string Member);

/// <summary>
/// The chain of <see cref="Chain"/> on SQLite. A row is known by its row id, which a rebuild keeps, and a column by the
/// member that it holds, which the steps of a migration rename.
/// </summary>
internal sealed partial class SqliteChain : IDisposable
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private readonly string _directory = Directory.CreateTempSubdirectory("goodb-chain-").FullName;
    private readonly MigrationAuthor _author;
    private readonly SqliteAppliedDatabase _database = SqliteAppliedDatabase.Create();

    private SchemaState _state = SchemaState.Empty;
    private List<SchemaSource>? _matched;
    private int _applied;
    private int _completed;

    public SqliteChain() => _author = new MigrationAuthor(new AuthoredDirectory(_directory));

    public async Task<ChainOutcome> RunAsync(
        IReadOnlyList<IReadOnlyList<(string Path, string Text)>> steps
    )
    {
        await using var database = _database;

        await database.ExecuteAsync("CREATE TABLE zz_exempt (table_id INTEGER, member TEXT)");

        foreach (var files in steps)
        {
            if (await StepAsync(files) is { } ended)
            {
                return ended;
            }
        }

        return await EndAsync();
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // Creates the migration to one schema and applies it over rows; the outcome when the chain ends at it, or null.
    private async Task<ChainOutcome?> StepAsync(IReadOnlyList<(string Path, string Text)> files)
    {
        var sources = files.Select(x => new SchemaSource(x.Path, x.Text, "snake_case")).ToList();

        if (DeclaredSchema.Read(sources, NamingConvention.SnakeCase).HasErrors)
        {
            return null;
        }

        var known = Migrations();
        _author.Create(new MigrationRequest(sources));

        if (Migrations().Except(known).SingleOrDefault() is not { } file)
        {
            return null;
        }

        await WriteRowsAsync();
        await _database.ExecuteAsync("DELETE FROM zz_exempt");

        var before = await ValuesAsync(Tables(_state));
        var written = File.ReadAllText(file);

        if (written.Contains("todo", StringComparison.Ordinal))
        {
            _completed++;
        }

        var person = ChainPerson.Complete(
            _directory,
            file,
            await KeysAsync(),
            SqliteChainWriter.Instance
        );

        if (person.HasNoRowToReference)
        {
            return new ChainOutcome(null, _applied, _completed, IsWarned: true);
        }

        var read = ReadableDirectory.From(new MigrationDirectory(_directory).Read());

        if (read.Directory is not { IsUndecided: false } readable)
        {
            return Failed(
                $"not read: {string.Join(" | ", read.Diagnostics.Select(x => x.Message))}"
            );
        }

        var directory = PreparedDirectory.Of(readable, SqliteMigrationDatabase.Instance);
        var report = await _database.ApplyAsync(directory);

        if (report.Refusal is { } refusal)
        {
            return IsOfTheRows(refusal, written, File.ReadAllText(file))
                ? new ChainOutcome(null, _applied, _completed, IsWarned: true)
                : Failed($"{refusal.Code}: {refusal.Message}");
        }

        _applied++;

        var replay = directory.InFileOrder.Replay;

        var units = ReplayUnit.Of([
            .. replay.Steps.Where(x => Path.GetFileName(x.File.Path) == Path.GetFileName(file)),
        ]);

        if (await LostAsync(before, units, replay.Final) is { } lost)
        {
            return Failed(lost);
        }

        _state = replay.Final;
        _matched = person.IsLeftOut ? null : sources;

        return null;
    }

    private static IReadOnlyList<PhysicalTable> Tables(SchemaState state) =>
        PhysicalLowering.TablesOf(state, [], NamingConvention.SnakeCase, earlier: []);

    private static string NameOf(PhysicalTable table) =>
        Renderer.QualifyTable(table.Declared.Table);

    // Kept tables and kept columns, which no application writes.
    private HashSet<string> Unwritten()
    {
        var tables = Tables(_state);
        var kept = _state.Entities.Select(x => x.Id).ToHashSet();
        var unwritten = tables.Where(x => kept.Contains(x.Id)).Select(NameOf).ToHashSet();

        foreach (var column in _state.Columns)
        {
            var table = tables.First(x => x.Declared.Entity == $"{column.Module}.{column.Entity}");
            unwritten.Add($"{NameOf(table)}.{column.Column}");
        }

        return unwritten;
    }

    // Two more rows in each table, as an application of its schema would write them.
    private async Task WriteRowsAsync()
    {
        var tables = Tables(_state);
        var unwritten = Unwritten();
        var written = tables.Where(x => !unwritten.Contains(NameOf(x))).ToList();
        var rows = new List<(PhysicalTable Table, long Row)>();

        await using var connection = await OpenAsync();
        await RunAsync(connection, "PRAGMA foreign_keys = OFF");

        foreach (var table in written)
        {
            for (var i = 0; i < 2; i++)
            {
                if (await InsertAsync(connection, table, unwritten) is { } row)
                {
                    rows.Add((table, row));
                }
            }
        }

        foreach (var (table, row) in rows)
        {
            await PointAsync(connection, tables, table, row, unwritten);
        }
    }

    // Null when the table takes no more rows, as one with a required unique Bool that has both.
    private static async Task<long?> InsertAsync(
        SqliteConnection connection,
        PhysicalTable table,
        HashSet<string> unwritten
    )
    {
        var name = NameOf(table);
        var next = (int)(await NumberAsync(connection, $"SELECT count(*) + 1 FROM {name}"));

        var columns = table
            .Columns.Select(x => x.Definition)
            .Where(x => !x.IsGenerated && !unwritten.Contains($"{name}.{x.Name}"))
            .ToList();

        foreach (var leaves in new[] { next % 3 == 0, true })
        {
            var values = columns.Select(x =>
                leaves && !x.NotNull && !x.PrimaryKey
                    ? "NULL"
                    : SqliteChainValues.Of(
                        x.DslType.Name,
                        next,
                        table
                            .Columns.Where(y => y.Definition.DslType.Name == x.DslType.Name)
                            .ToList()
                            .FindIndex(y => y.Definition.Name == x.Name)
                    )
            );

            var insert =
                columns.Count == 0
                    ? $"INSERT INTO {name} DEFAULT VALUES"
                    : $"INSERT INTO {name} ({string.Join(", ", columns.Select(x => Renderer.Quote(x.Name)))}) "
                        + $"VALUES ({string.Join(", ", values)})";

            try
            {
                return await NumberAsync(connection, insert + " RETURNING rowid");
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                // Tried again without what may be left out.
            }
        }

        return null;
    }

    private static async Task PointAsync(
        SqliteConnection connection,
        IReadOnlyList<PhysicalTable> tables,
        PhysicalTable table,
        long row,
        HashSet<string> unwritten
    )
    {
        var name = NameOf(table);

        foreach (var key in table.ForeignKeys)
        {
            var column = key.Definition.Columns[0].Column;

            if (unwritten.Contains($"{name}.{column}"))
            {
                continue;
            }

            var target = NameOf(tables.First(x => x.Id == key.TargetId));
            var referenced = Renderer.Quote(key.Definition.Columns[0].Referenced);
            var quoted = Renderer.Quote(column);

            var place = table
                .ForeignKeys.Where(x => x.TargetId == key.TargetId)
                .ToList()
                .IndexOf(key);

            var picked =
                $"(SELECT p.{referenced} FROM {target} p ORDER BY (p.rowid + {row} + {place}) % 97, p.rowid LIMIT 1)";

            var isRequired =
                table.Columns.First(x => x.Definition.Name == column).Definition
                is { NotNull: true }
                    or { PrimaryKey: true };

            var found = await NumberAsync(
                connection,
                $"SELECT count(*) FROM {target} WHERE {referenced} IS NOT NULL"
            );

            var statement =
                found == 0 && isRequired ? $"DELETE FROM {name} WHERE rowid = {row}"
                : found == 0 ? $"UPDATE {name} SET {quoted} = NULL WHERE rowid = {row}"
                : $"UPDATE {name} SET {quoted} = CASE WHEN {quoted} IS NULL THEN NULL ELSE {picked} END WHERE rowid = {row}";

            try
            {
                await RunAsync(connection, statement);
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                await RunAsync(connection, $"DELETE FROM {name} WHERE rowid = {row}");

                return;
            }
        }
    }

    private async Task<Dictionary<SqliteCell, string>> ValuesAsync(
        IReadOnlyList<PhysicalTable> tables
    )
    {
        var values = new Dictionary<SqliteCell, string>();
        await using var connection = await OpenAsync();

        foreach (var table in tables)
        {
            var names = string.Concat(
                table.Columns.Select(x => $", CAST({Renderer.Quote(x.Definition.Name)} AS TEXT)")
            );

            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT rowid{names} FROM {NameOf(table)}";
            await using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                var row = reader.GetInt64(0);
                values[new SqliteCell(table.Id, row, string.Empty)] = "row";

                for (var i = 0; i < table.Columns.Count; i++)
                {
                    if (!reader.IsDBNull(i + 1))
                    {
                        var column = table.Columns[i];

                        values[new SqliteCell(table.Id, row, column.Member)] = Written(
                            column.Definition.DslType.Name,
                            reader.GetString(i + 1)
                        );
                    }
                }
            }
        }

        return values;
    }

    // A widening changes how a value is written, not the value.
    private static string Written(string type, string value) =>
        type == "Decimal" && value.Contains('.', StringComparison.Ordinal)
            ? value.TrimEnd('0').TrimEnd('.')
            : value;

    // The first value that the migration lost or changed without a 'drop' of it, or null.
    private async Task<string?> LostAsync(
        IReadOnlyDictionary<SqliteCell, string> before,
        IReadOnlyList<ReplayUnit> units,
        SchemaState final
    )
    {
        var exempt = (
            await _database.RowsAsync("SELECT table_id, member FROM zz_exempt")
        ).ToHashSet();

        // A migration whose statements change nothing has no step.
        var tables = Tables(units.Count == 0 ? final : units[^1].After);
        var after = await ValuesAsync(tables);

        foreach (var (cell, value) in before)
        {
            var (member, isDropped, isExempt) = (cell.Member, false, false);

            foreach (var unit in units)
            {
                var was = Tables(unit.Before).FirstOrDefault(x => x.Id == cell.Table);
                var now = Tables(unit.After).FirstOrDefault(x => x.Id == cell.Table);
                var origins = MemberOrigins.Of(unit);

                var next =
                    member.Length == 0
                        ? member
                        : now
                            ?.Columns.FirstOrDefault(x =>
                                origins.Before(new(cell.Table, x.Member)) == member
                            )
                            ?.Member;

                if (was is not null && (now is null || next is null))
                {
                    isDropped = unit.Steps.Any(x =>
                        x is MemberStep { Change: DropMember } or { Statement: DropDeclaration }
                    );

                    if (!isDropped)
                    {
                        return $"{unit.Statement.GetType().Name} lost the member {member} of {was.Declared.Entity}";
                    }

                    break;
                }

                member = next ?? member;
                isExempt |= exempt.Contains($"{cell.Table}|{member}");
            }

            var held = after.GetValueOrDefault(cell with { Member = member });

            if (!isDropped && !isExempt && held != value)
            {
                var table = tables.FirstOrDefault(x => x.Id == cell.Table)?.Declared.Entity;

                return $"lost: {table}.{member} row {cell.Row} was '{value}', is '{held ?? "nothing"}'";
            }
        }

        return null;
    }

    private async Task<ChainOutcome> EndAsync()
    {
        var passed = new ChainOutcome(null, _applied, _completed, IsWarned: false);

        if (_applied == 0)
        {
            return passed;
        }

        await _database.ExecuteAsync("DROP TABLE zz_exempt");

        var difference = await DifferenceAsync();

        if (difference.Length > 0)
        {
            return Failed($"catalogue:\n{difference}");
        }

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

    // Against a database made of the tables of the state, what is kept among them.
    private async Task<string> DifferenceAsync()
    {
        await using var created = SqliteAppliedDatabase.Create();

        foreach (var table in Tables(_state))
        {
            var statement = Goodb.Migrations.Translation.Sqlite.SqliteShape.Of(table).Statement;

            await created.ExecuteAsync(
                $"CREATE TABLE {NameOf(table)} ({Renderer.TableElements(statement)})"
            );
        }

        var expected = await DatabaseCatalog.OfMigratedSqliteAsync(created.ConnectionString);
        var actual = await DatabaseCatalog.OfMigratedSqliteAsync(_database.ConnectionString);

        return string.Join(
            '\n',
            actual
                .Except(expected)
                .Select(x => "has " + x)
                .Concat(expected.Except(actual).Select(x => "lacks " + x))
        );
    }

    private async Task<Dictionary<string, ChainKey>> KeysAsync()
    {
        var keys = new Dictionary<string, ChainKey>();
        await using var connection = await OpenAsync();

        foreach (var table in Tables(_state))
        {
            foreach (var column in table.Columns.Where(x => IsKeyType(x.Definition.DslType.Name)))
            {
                var name = Renderer.Quote(column.Definition.Name);

                await using var command = connection.CreateCommand();

                command.CommandText =
                    $"SELECT {name} FROM {NameOf(table)} WHERE {name} IS NOT NULL ORDER BY 1 LIMIT 1";

                if (await command.ExecuteScalarAsync() is { } found)
                {
                    keys[$"{table.Id}.{column.Member}"] = new ChainKey(
                        column.Definition.DslType.Name,
                        Convert.ToString(found, CultureInfo.InvariantCulture)!
                    );
                }
            }
        }

        return keys;
    }

    private static bool IsKeyType(string type) =>
        type is "Byte" or "Short" or "Int" or "Long" or "String" or "Char" or "Uuid";

    private async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection(_database.ConnectionString + ";Pooling=False");
        await connection.OpenAsync();
        connection.CreateCollation("goodb_decimal", string.CompareOrdinal);

        return connection;
    }

    private static async Task RunAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> NumberAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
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

    private List<string> Migrations() =>
        Directory
            .EnumerateFiles(_directory, "*.goml", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .ToList();

    // What no person can help, as on PostgreSQL.
    private static bool IsOfTheRows(MigrationRefusal refusal, string written, string completed) =>
        (refusal.Code == "ORM244" && Warning().IsMatch(written))
        || refusal.Message.Contains(ChainDeclaration.NoValuesLeft, StringComparison.Ordinal)
        || Column().Match(refusal.Message) is { Success: true } column
            && completed.Split('\n').Any(x => IsUniqueBool(x, column.Groups["name"].Value));

    private static bool IsUniqueBool(string line, string column) =>
        line.Contains("@unique", StringComparison.Ordinal)
        && Regex.IsMatch(line, @": Bool\b(?!\?)")
        && Regex.IsMatch(line, $@"\b{column}: |@column\(""{column}""\)");

    [GeneratedRegex(
        "(?:has rows with no \"|no value for \"|NOT NULL constraint failed: [\\w.]+\\.)(?<name>\\w+)"
    )]
    private static partial Regex Column();

    [GeneratedRegex("may not satisfy|may refer to|may repeat|may not be unique")]
    private static partial Regex Warning();
}
