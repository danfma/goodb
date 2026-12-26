using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Translation;

/// <summary>What one migration does to a PostgreSQL database.</summary>
/// <param name="File">The migration.</param>
/// <param name="Changes">What runs, in order.</param>
/// <param name="Problem">Why there is no SQL for it (<c>ORM243</c>), with the line, or null.</param>
/// <param name="Skipped">The <c>sql</c> blocks that name other databases alone, as <c>line 3</c>.</param>
internal sealed record TranslatedMigration(
    MigrationFile File,
    IReadOnlyList<SourcedChange> Changes,
    string? Problem,
    IReadOnlyList<int> Skipped
);

/// <summary>
/// Makes the steps of a replay into the changes of a database (031, piece G): from the states around each step, never
/// from the text. What is a change of the model alone, as a member that takes another name and keeps its column, runs
/// nothing.
/// </summary>
internal sealed class MigrationTranslation
{
    private readonly NamingConvention _convention;
    private readonly DatabaseSchemas _schemas;
    private readonly ForeignKeysInDatabase _foreignKeys = new();

    // The tables of the state that the last unit left, and where each of them was last changed.
    private IReadOnlyList<PhysicalTable> _tables = [];

    private MigrationTranslation(NamingConvention convention)
    {
        _convention = convention;
        _schemas = new DatabaseSchemas(convention);
    }

    /// <param name="files">The migrations that <paramref name="replay"/> read, in its order.</param>
    /// <param name="replay">A replay without diagnostics, but those of a <c>todo</c>.</param>
    /// <param name="convention">Its naming convention.</param>
    public static IReadOnlyList<TranslatedMigration> Of(
        IReadOnlyList<MigrationFile> files,
        ReplayResult replay,
        NamingConvention convention
    )
    {
        var translation = new MigrationTranslation(convention);
        var steps = replay.Steps.ToLookup(x => x.File.Path);

        return [.. files.Select(x => translation.Translate(x, [.. steps[x.Path]]))];
    }

    private TranslatedMigration Translate(MigrationFile file, IReadOnlyList<ReplayStep> steps)
    {
        var migration = new Translating(file);
        var units = ReplayUnit.Of(steps).ToList();

        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];

            if (unit.IsRun)
            {
                Flush(migration);
                Run(migration, unit);

                continue;
            }

            var later = units.Skip(i + 1).SelectMany(x => x.Steps).Select(x => x.After);
            var after = PhysicalLowering.TablesOf(unit.After, later, _convention);

            // Statements that only make sense together, as two entities that exchange their tables, go as one.
            while (HasOneNameTwice(after) && i + 1 < units.Count && !units[i + 1].IsRun)
            {
                foreach (var step in units[i + 1].Steps)
                {
                    unit.Add(step);
                }

                units.RemoveAt(i + 1);
                later = units.Skip(i + 1).SelectMany(x => x.Steps).Select(x => x.After);
                after = PhysicalLowering.TablesOf(unit.After, later, _convention);
            }

            if (HasOneNameTwice(after))
            {
                migration.Refuse(
                    unit,
                    "two things have one name here, and the statement that ends that comes after other SQL"
                );
            }

            Change(migration, unit, after);
        }

        Flush(migration);

        return migration.Result();
    }

    private void Change(Translating migration, ReplayUnit unit, IReadOnlyList<PhysicalTable> after)
    {
        var changes = new OrderedChanges();
        var before = _schemas.Follow(unit, _tables, after, changes);
        var origins = MemberOrigins.Of(unit);

        if (TableComparison.Write(before, after, origins, _foreignKeys, changes) is { } problem)
        {
            migration.Refuse(unit, problem);
        }

        var was = before.ToDictionary(x => x.Id, x => x.Table);

        // A schema is asked for by a table that is new or that goes to it.
        _schemas.Ensure(
            after.Where(x => !was.TryGetValue(x.Id, out var table) || table != x.Table),
            changes
        );

        migration.Add(unit.Statement, changes.InOrder().Concat(PoliciesRemovedBy(unit.Statement)));

        _tables = after;
    }

    private void Run(Translating migration, ReplayUnit unit)
    {
        switch (unit.Statement)
        {
            case SqlBlock sql:
                migration.Add(sql);
                break;
            case Declare declare:
                Declared(migration, unit, declare);
                break;
        }
    }

    private void Declared(Translating migration, ReplayUnit unit, Declare declare)
    {
        var blocks = declare.Run.OfType<SqlBlock>().ToList();

        if (blocks.Count > 0 && !blocks.Any(x => x.Dialects.HasFlag(SqlDialects.PostgreSql)))
        {
            migration.Refuse(unit, "'declare' has nothing to run on postgres");
        }

        var after = PhysicalLowering.TablesOf(unit.After, [], _convention);

        if (PolicyComparison.BringsGuard(_tables, after))
        {
            migration.Refuse(
                unit,
                "'declare' writes no policy and no session default: make that change outside 'declare'"
            );
        }

        foreach (var drop in DropsOf(declare, _tables, after, MemberOrigins.Of(unit)))
        {
            migration.Add(declare, [new DropStated(drop)]);
        }

        migration.Add(declare, PoliciesRemovedBy(declare));

        foreach (var block in blocks)
        {
            migration.Add(block);
        }

        _schemas.Take(unit.After, after);
        _foreignKeys.Take(after);
        _tables = after;
    }

    // A policy that a statement removes is allowed to go as a table is that it drops: what it kept apart is open.
    private static IEnumerable<DropStated> PoliciesRemovedBy(ChangeStatement statement)
    {
        var alterations = statement switch
        {
            AlterEntity alter => [alter],
            Declare declare => declare.Changes.OfType<AlterEntity>(),
            _ => [],
        };

        return alterations
            .Where(x => x.Changes.Any(y => y is RemovePolicy))
            .Select(x => new DropStated($"a policy of entity {x.Entity.Module}.{x.Entity.Name}"));
    }

    // The keys that the statements since the last SQL of a person brought.
    private void Flush(Translating migration)
    {
        foreach (var change in _foreignKeys.Missing(_tables))
        {
            migration.AddForeignKey(change);
        }
    }

    // What a 'declare' takes away: a person wrote the SQL that does it.
    private static IEnumerable<string> DropsOf(
        Declare declare,
        IReadOnlyList<PhysicalTable> before,
        IReadOnlyList<PhysicalTable> after,
        MemberOrigins origins
    )
    {
        var saysDrop = declare.Changes.Any(x =>
            x is DropDeclaration
            || (x is AlterEntity alter && alter.Changes.Any(y => y is DropMember))
        );

        if (!saysDrop)
        {
            yield break;
        }

        foreach (var table in before)
        {
            var now = after.FirstOrDefault(x => x.Id == table.Id);

            if (now is null)
            {
                yield return $"table \"{table.Table.Schema}\".\"{table.Table.Name}\"";

                continue;
            }

            // By what each column of the state after was, since a name may be dropped and given again.
            var staying = now
                .Columns.Select(x => origins.Before(new(now.Id, x.Member)))
                .ToHashSet();

            var columns = table
                .Columns.Where(x => !staying.Contains(x.Member))
                .Select(x =>
                    $"column \"{table.Table.Schema}\".\"{table.Table.Name}\".\"{x.Definition.Name}\""
                );

            foreach (var column in columns)
            {
                yield return column;
            }
        }
    }

    // A table or an index of one schema, or a column or a constraint of one table.
    private static bool HasOneNameTwice(IReadOnlyList<PhysicalTable> tables)
    {
        var relations = tables
            .Select(x => (x.Table.Schema, x.Table.Name))
            .Concat(
                tables.SelectMany(x =>
                    x.Constraints.Where(c =>
                            c.Kind
                                is Goodb.SourceGeneration.Ir.ConstraintIrKind.PrimaryKey
                                    or Goodb.SourceGeneration.Ir.ConstraintIrKind.Unique
                        )
                        .Select(c => (x.Table.Schema, c.Name))
                )
            )
            .ToList();

        return relations.Distinct().Count() != relations.Count
            || tables.Any(x =>
                HasTwoKeys(x)
                || x.Columns.Select(c => c.Definition.Name).Distinct().Count() != x.Columns.Count
                || x.Constraints.Select(c => c.Name).Distinct().Count() != x.Constraints.Count
            );
    }

    // As two members that are each written '@primary', which the replay sees at the end of the file alone.
    private static bool HasTwoKeys(PhysicalTable table)
    {
        var declared = (table.Declared.TableConstraints ?? [])
            .Where(x => x.Kind == Goodb.SourceGeneration.Ir.ConstraintIrKind.PrimaryKey)
            .ToList();

        var onColumns = table.Declared.Columns.Count(x =>
            x.PrimaryKey && !declared.Any(key => key.Columns.Contains(x.Name))
        );

        return declared.Count + onColumns > 1;
    }

    // One migration while it is translated.
    private sealed class Translating(MigrationFile file)
    {
        private readonly List<SourcedChange> _changes = [];
        private readonly List<int> _skipped = [];
        private readonly string _fileName = file.Path.Split('/', '\\').Last();

        private StatementSource _last;
        private string? _problem;

        public void Add(ChangeStatement statement, IEnumerable<DatabaseChange> changes)
        {
            _last = Source(statement);
            _changes.AddRange(changes.Select(x => new SourcedChange(x, _last)));
        }

        public void Add(SqlBlock block)
        {
            if (!block.Dialects.HasFlag(SqlDialects.PostgreSql))
            {
                _skipped.Add(LineOf(block));

                return;
            }

            Add(block, [new RunSql(block.Dialects, block.Body)]);
        }

        // Told at the last statement before it that changed the model.
        public void AddForeignKey(DatabaseChange change) =>
            _changes.Add(new SourcedChange(change, _last));

        public void Refuse(ReplayUnit unit, string problem) =>
            _problem ??= $"line {LineOf(unit.Statement)}: {problem}";

        public TranslatedMigration Result() => new(file, _changes, _problem, _skipped);

        private StatementSource Source(ChangeStatement statement) =>
            StatementSource.From($"{_fileName}({LineOf(statement)})");

        private static int LineOf(ChangeStatement statement) =>
            statement.Location.LineSpan.Start.Line + 1;
    }
}
