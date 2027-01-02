using System;
using Goodb.Migrations.Changes;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema.Policies;
using MigrationAddPolicy = Goodb.SourceGeneration.Parsing.Migrations.AddPolicy;

namespace Goodb.Migrations.Translation;

/// <summary>
/// Makes the steps of a replay into the changes of a database (031, piece G): from the states around each step, never
/// from the text. What is a change of the model alone, as a member that takes another name and keeps its column, runs
/// nothing.
/// </summary>
internal sealed class MigrationTranslation
{
    private readonly NamingConvention _convention;
    private readonly IDatabaseTranslation _database;
    private readonly IDatabaseEvolution _evolution;

    // Every statement of an extension of the migrations, in their order, to tell where each is moved afterwards.
    private readonly IReadOnlyList<ExtensionStatement> _extensions;

    private readonly ViewsInDatabase _views;

    // The tables of the state that the last unit left.
    private IReadOnlyList<PhysicalTable> _tables = [];

    private MigrationTranslation(
        NamingConvention convention,
        IDatabaseTranslation database,
        IReadOnlyList<ExtensionStatement> extensions
    )
    {
        _extensions = extensions;
        _convention = convention;
        _database = database;
        _evolution = database.Begin(convention);
        _views = new ViewsInDatabase(convention, database, _evolution);
    }

    /// <param name="files">The migrations that <paramref name="replay"/> read, in its order.</param>
    /// <param name="replay">A replay without diagnostics, but those of a <c>todo</c>.</param>
    /// <param name="convention">Its naming convention.</param>
    /// <param name="database">What the database that the migrations are for decides.</param>
    public static IReadOnlyList<TranslatedMigration> Of(
        IReadOnlyList<MigrationFile> files,
        ReplayResult replay,
        NamingConvention convention,
        IDatabaseTranslation database
    )
    {
        var extensions = replay.Steps.Select(x => x.Statement).OfType<ExtensionStatement>();

        var translation = new MigrationTranslation(
            convention,
            database,
            [.. extensions.Distinct()]
        );

        var steps = replay.Steps.ToLookup(x => x.File.Path);

        return [.. files.Select(x => translation.Translate(x, [.. steps[x.Path]]))];
    }

    private TranslatedMigration Translate(MigrationFile file, IReadOnlyList<ReplayStep> steps)
    {
        var migration = new Translating(file, _database);
        var before = _tables;
        var adopted = new List<Adopted>();
        var units = ReplayUnit.Of(steps).ToList();
        _views.BeginMigration();

        for (var i = 0; i < units.Count; i++)
        {
            if (units[i].IsRun)
            {
                PutOff(migration);

                migration.AddFollowing(
                    units[i].Statement is Declare
                        ? _views.MakeWayForAny()
                        : _views.TakeTo(units[i].Before),
                    _tables
                );

                Run(migration, units, i);

                if (MayWriteRows(units[i].Steps[0]))
                {
                    _views.RowsMayChange();
                }
            }
            else if (units[i].Statement is ExtensionStatement extension)
            {
                // It changes no table.
                var changes = _evolution.Extend(
                    extension,
                    units[i].Before,
                    LaterSchemasOf(extension)
                );

                migration.Add(extension, changes, _tables, _tables);
            }
            else if (units[i].Statement is CreateEntity { MakesTheTable: false } stated)
            {
                if (stated.IsView)
                {
                    PutOff(migration);

                    migration.AddFollowing(
                        _views.Leave(units[i], stated.Entity, out var unleft),
                        _tables
                    );

                    if (unleft is not null)
                    {
                        migration.Refuse(units[i], unleft);
                    }
                }

                // 049: what a table is to the project changes, and the database keeps it as it is.
                Stated(migration, units[i], stated.Entity, TablesAfter(units, i));
            }
            else
            {
                var after = Join(units, i);
                var start = migration.Count;
                var tables = _tables;
                adopted.Add(Change(migration, units[i], after));
                var written = migration.ChangesFrom(start);
                var way = _views.MakeWay(written);
                _views.FollowSchemas(written);

                // One that stays fills a column, which a view may read.
                if (written.Any(x => x.TouchesRows))
                {
                    _views.RowsMayChange();
                }

                var followed = _views.Follow(units[i], out var unfollowed);
                IReadOnlyList<DatabaseChange> views = [.. way, .. followed];

                if (unfollowed is not null)
                {
                    migration.Refuse(units[i], unfollowed);
                }

                migration.AddBefore(start, units[i].Statement, views, tables);
            }
        }

        PutOff(migration);

        if (steps.Count > 0)
        {
            migration.AddFollowing(_views.TakeTo(steps[^1].After), _tables);
        }

        migration.AddFollowing(_views.CatchUp(), _tables);

        Judge(migration, adopted, steps, before);

        return migration.Result(_evolution);
    }

    // An adopted index or column is looked for before the migration runs, so the whole of it is judged.
    private void Judge(
        Translating migration,
        List<Adopted> adopted,
        IReadOnlyList<ReplayStep> steps,
        IReadOnlyList<PhysicalTable> before
    )
    {
        if (adopted.All(x => x.IsNothing))
        {
            return;
        }

        var rules = new AdoptionRules(
            [.. before, .. PhysicalLowering.ExternalTablesOf(steps[0].Before, _convention)],
            _tables,
            MemberOrigins.Of(steps),
            _database
        );

        foreach (var column in adopted.SelectMany(x => x.Columns))
        {
            if (rules.ProblemOf(column) is { } problem)
            {
                migration.Refuse(column.Unit, problem);
            }
        }

        foreach (var index in adopted.SelectMany(x => x.Indexes))
        {
            if (rules.ProblemOf(index) is { } problem)
            {
                migration.Refuse(index.Unit, problem);
            }
        }
    }

    // Only the table of the entity changes hands: what the others wait for, such as a key to it, stays. The tables of
    // the project hold no external one, so that one that is handed over is forgotten, and never dropped.
    private void Stated(
        Translating migration,
        ReplayUnit unit,
        DeclarationName entity,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var name = $"{entity.Module}.{entity.Name}";
        IReadOnlyList<DatabaseChange> stated = [];

        if (after.FirstOrDefault(x => x.Declared.Entity == name) is { } adopted)
        {
            stated = _evolution.TakeAsStated(adopted);
        }
        else if (_tables.FirstOrDefault(x => x.Declared.Entity == name) is { } handedOver)
        {
            _evolution.Forget(handedOver.Id);
        }

        migration.Add(unit.Statement, stated, _tables, after);
        _tables = after;
    }

    // Where the statements after this one move it, until one drops it.
    private IReadOnlyList<string> LaterSchemasOf(ExtensionStatement statement) =>
        [
            .. _extensions
                .SkipWhile(x => !ReferenceEquals(x, statement))
                .Skip(1)
                .Where(x => x.Extension.Name == statement.Extension.Name)
                .TakeWhile(x => x is not DropExtension)
                .OfType<AlterExtension>()
                .Select(x => x.Schema),
        ];

    // Takes into the unit at that place those after it while its tables have one name twice, and gives its tables:
    // statements that only make sense together, as two entities that exchange their tables, go as one. What says what a
    // table is to the project is not taken in, as that would drop the one that is handed over.
    private IReadOnlyList<PhysicalTable> Join(List<ReplayUnit> units, int at)
    {
        var after = TablesAfter(units, at);

        while (_database.NamesClash(after) && at + 1 < units.Count && CanBeJoined(units[at + 1]))
        {
            foreach (var step in units[at + 1].Steps)
            {
                units[at].Add(step);
            }

            units.RemoveAt(at + 1);
            after = TablesAfter(units, at);
        }

        return after;
    }

    private IReadOnlyList<PhysicalTable> TablesAfter(List<ReplayUnit> units, int at) =>
        PhysicalLowering.TablesOf(
            units[at].After,
            NearbyState.LeftBy(units.Skip(at + 1).SelectMany(x => x.Steps)),
            _convention,
            NearbyState.FoundBy([.. units.Take(at + 1)])
        );

    private static bool CanBeJoined(ReplayUnit unit) =>
        !unit.IsRun && unit.Statement is not CreateEntity { MakesTheTable: false };

    private Adopted Change(
        Translating migration,
        ReplayUnit unit,
        IReadOnlyList<PhysicalTable> after
    )
    {
        if (_database.NamesClash(after))
        {
            migration.Refuse(
                unit,
                "two things have one name here, and the statement that ends that comes after other SQL"
            );
        }

        var (changes, problem) = _evolution.Change(unit, _tables, after);

        if (problem is not null)
        {
            migration.Refuse(unit, problem);
        }

        var columns = ColumnAdoption.Of(unit, changes, after, _database);
        var adoption = IndexAdoption.Of(unit, columns.Changes, after, _database);

        migration.Add(
            unit.Statement,
            [.. adoption.Changes, .. PoliciesRemovedBy(unit)],
            _tables,
            after
        );
        _tables = after;

        return new Adopted(adoption.Adopted, columns.Adopted);
    }

    private void Run(Translating migration, List<ReplayUnit> units, int at)
    {
        var unit = units[at];

        switch (unit.Steps[0])
        {
            case DataStep data:
                Write(migration, unit, data);
                break;
            case { Statement: SqlBlock sql }:
                migration.Add(sql, _tables);
                break;
            case { Statement: Declare declare }:
                Declared(migration, unit, declare, TablesAfter(units, at));
                break;
            case { Statement: Todo }:
                break;
            default:
                throw new NotSupportedException(unit.Statement.GetType().Name);
        }
    }

    // The SQL of a person is not read, so it counts as what writes. After a 'declare' every view is made again.
    private bool MayWriteRows(ReplayStep step) =>
        step is DataStep
        || step.Statement is SqlBlock sql && sql.Dialects.HasFlag(_database.Dialect);

    // A call that has no name here has no SQL to be written in, so the statement gives no change.
    private void Write(Translating migration, ReplayUnit unit, DataStep data)
    {
        if (data.Unavailable.FirstOrDefault(x => x.Database == _database.Database) is { } call)
        {
            migration.RefuseCall(
                unit,
                $"'{call.Member}' has a default that calls '{call.Function}', which has no name "
                    + $"for {_database.DialectName}; assign '{call.Member}'"
            );

            return;
        }

        migration.Add(
            data.Written,
            [_evolution.WriteRows(data.Plan.Statement, data.Plan.Binds, _tables)],
            _tables,
            _tables
        );
    }

    private void Declared(
        Translating migration,
        ReplayUnit unit,
        Declare declare,
        IReadOnlyList<PhysicalTable> after
    )
    {
        var blocks = declare.Run.OfType<SqlBlock>().ToList();

        if (blocks.Count > 0 && !blocks.Any(x => x.Dialects.HasFlag(_database.Dialect)))
        {
            migration.Refuse(unit, $"'declare' has nothing to run on {_database.DialectName}");
        }

        if (AdoptsAnIndex(declare))
        {
            migration.Refuse(
                unit,
                "'declare' looks for no index: write that 'adopt' outside 'declare'"
            );
        }

        if (AdoptsAColumn(declare))
        {
            migration.Refuse(
                unit,
                "'declare' looks for no column: write that 'adopt' outside 'declare'"
            );
        }

        var origins = MemberOrigins.Of(unit);

        if (DeclaredGuards.ChangesGuards(_tables, after, origins))
        {
            migration.Refuse(
                unit,
                "'declare' writes no policy and no session default: make that change outside 'declare'"
            );
        }

        var drops = DropsOf(declare, _tables, after, origins)
            .Select(x => new DropStated(x))
            .ToList();

        migration.AddDeclared(declare, drops, blocks, _tables, after);

        _evolution.TakeAsMade(unit, after);
        _tables = after;
    }

    private static bool AdoptsAnIndex(Declare declare) =>
        declare
            .Changes.OfType<AlterEntity>()
            .SelectMany(x => x.Changes)
            .Any(x => x is AddIndex { IsAdopted: true });

    private static bool AdoptsAColumn(Declare declare) =>
        declare
            .Changes.OfType<AlterEntity>()
            .SelectMany(x => x.Changes)
            .Any(x => x is AddMember { IsAdopted: true });

    // What the database put off, as the foreign keys that the statements since the last SQL of a person brought.
    private void PutOff(Translating migration)
    {
        var changes = _evolution.PutOff(_tables);

        migration.AddFollowing(_views.MakeWay(changes), _tables);
        migration.AddFollowing(changes, _tables);
    }

    // A policy that a statement removes is allowed to go as a table is that it drops: what it kept apart is open.
    // Gaining 'force: true' alone (replacing an unforced policy with the same forced policy) narrows and is not
    // destructive; losing 'force: true' widens and needs --allow-destructive (082). One that reads the same setting by the value
    // of another module is the same in the database (123).
    private static IEnumerable<DropStated> PoliciesRemovedBy(ReplayUnit unit) =>
        unit
            .Steps.GroupBy(x => x.Statement, ReferenceEqualityComparer.Instance)
            .Select(x =>
                x.Key is AlterEntity alter
                    ? PolicyDropOf(alter, x.First().Before, x.Last().After)
                    : null
            )
            .OfType<DropStated>();

    private static DropStated? PolicyDropOf(
        AlterEntity alter,
        SchemaState before,
        SchemaState after
    )
    {
        var removed = alter.Changes.OfType<RemovePolicy>().ToList();

        if (removed.Count == 0)
        {
            return null;
        }

        var remaining = alter.Changes.OfType<MigrationAddPolicy>().ToList();
        var seenBefore = before.SessionsSeenBy(alter.Entity.Module!);
        var seenAfter = after.SessionsSeenBy(alter.Entity.Module!);

        var classifications = removed
            .Select(x =>
                ClassifyRemoval(
                    x,
                    remaining,
                    (old, now) =>
                        SettingsOfPolicy.AreOneWithoutForce(old, seenBefore, now, seenAfter)
                )
            )
            .ToList();

        var entity = $"{alter.Entity.Module}.{alter.Entity.Name}";

        return classifications.Contains(PolicyRemovalKind.Policy)
                ? new DropStated($"a policy of entity {entity}")
            : classifications.Contains(PolicyRemovalKind.Force)
                ? new DropStated($"FORCE ROW LEVEL SECURITY of entity {entity}")
            : null;
    }

    private static PolicyRemovalKind ClassifyRemoval(
        RemovePolicy removal,
        List<MigrationAddPolicy> remaining,
        Func<PolicyModel, PolicyModel, bool> isOneWithoutForce
    )
    {
        var replacement =
            remaining.FirstOrDefault(x => removal.Policy.IsSameWithoutForce(x.Policy))
            ?? remaining.FirstOrDefault(x => isOneWithoutForce(removal.Policy, x.Policy));

        if (replacement is null)
        {
            return PolicyRemovalKind.Policy;
        }

        remaining.Remove(replacement);

        return removal.Policy.IsForced && !replacement.Policy.IsForced
            ? PolicyRemovalKind.Force
            : PolicyRemovalKind.ForceAdded;
    }

    private enum PolicyRemovalKind
    {
        ForceAdded,
        Force,
        Policy,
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
                .Columns.Where(x => x.Definition.Kept is null && !staying.Contains(x.Member))
                .Select(x =>
                    $"column \"{table.Table.Schema}\".\"{table.Table.Name}\".\"{x.Definition.Name}\""
                );

            foreach (var column in columns)
            {
                yield return column;
            }
        }
    }

    // What the statements of one unit adopt.
    private sealed record Adopted(
        IReadOnlyList<AdoptedIndex> Indexes,
        IReadOnlyList<AdoptedColumn> Columns
    )
    {
        public bool IsNothing => Indexes.Count == 0 && Columns.Count == 0;
    }

    // One migration while it is translated.
    private sealed class Translating(MigrationFile file, IDatabaseTranslation database)
    {
        private readonly List<TranslatedUnit> _units = [];
        private readonly List<int> _skipped = [];
        private readonly string _fileName = FileNameOf(file);

        // The file itself, until a statement of it runs.
        private StatementSource _last = StatementSource.From($"{FileNameOf(file)}(1)");
        private string? _problem;
        private string? _unnamedCall;

        public int Count => _units.Count;

        public void Add(
            ChangeStatement statement,
            IReadOnlyList<DatabaseChange> changes,
            IReadOnlyList<PhysicalTable> before,
            IReadOnlyList<PhysicalTable> after
        )
        {
            _last = Source(statement);
            var sourced = changes.Select(x => new SourcedChange(x, _last));
            _units.Add(new TranslatedUnit([.. sourced], before, after));
        }

        // One unit for the whole of it: what the SQL of a person leaves halfway is not known.
        public void AddDeclared(
            Declare declare,
            IReadOnlyList<DropStated> drops,
            IReadOnlyList<SqlBlock> blocks,
            IReadOnlyList<PhysicalTable> before,
            IReadOnlyList<PhysicalTable> after
        )
        {
            List<SourcedChange> changes =
            [
                .. drops.Select(x => new SourcedChange(x, Source(declare))),
                .. blocks.Where(RunsHere).Select(x => new SourcedChange(Sql(x), Source(x))),
            ];

            if (changes.Count > 0)
            {
                _last = changes[^1].Source;
            }

            _units.Add(new TranslatedUnit(changes, before, after));
        }

        // SQL of a person outside a 'declare' changes no table of the model.
        public void Add(SqlBlock block, IReadOnlyList<PhysicalTable> tables)
        {
            if (RunsHere(block))
            {
                Add(block, [Sql(block)], tables, tables);
            }
        }

        // Told at the last statement before it that changed the model.
        public void AddFollowing(
            IReadOnlyList<DatabaseChange> changes,
            IReadOnlyList<PhysicalTable> tables
        )
        {
            if (changes.Count > 0)
            {
                var sourced = changes.Select(x => new SourcedChange(x, _last));
                _units.Add(new TranslatedUnit([.. sourced], tables, tables));
            }
        }

        public IReadOnlyList<DatabaseChange> ChangesFrom(int unit) =>
            [.. _units.Skip(unit).SelectMany(x => x.Changes).Select(x => x.Change)];

        // What has to go before a unit that is written already.
        public void AddBefore(
            int unit,
            ChangeStatement statement,
            IReadOnlyList<DatabaseChange> changes,
            IReadOnlyList<PhysicalTable> tables
        )
        {
            if (changes.Count > 0)
            {
                var source = Source(statement);

                _units.Insert(
                    unit,
                    new TranslatedUnit(
                        [.. changes.Select(x => new SourcedChange(x, source))],
                        tables,
                        tables
                    )
                );
            }
        }

        public void Refuse(ReplayUnit unit, string problem) =>
            _problem ??= $"line {LineOf(unit.Statement)}: {problem}";

        public void RefuseCall(ReplayUnit unit, string problem)
        {
            _unnamedCall ??= $"line {LineOf(unit.Statement)}: {problem}";
            Refuse(unit, problem);
        }

        public TranslatedMigration Result(IDatabaseEvolution evolution) =>
            new(file, evolution.Complete(_units), _problem, _skipped)
            {
                UnnamedCall = _unnamedCall,
            };

        private bool RunsHere(SqlBlock block)
        {
            if (block.Dialects.HasFlag(database.Dialect))
            {
                return true;
            }

            _skipped.Add(LineOf(block));

            return false;
        }

        private StatementSource Source(ChangeStatement statement) =>
            StatementSource.From($"{_fileName}({LineOf(statement)})");

        private static string FileNameOf(MigrationFile file) => file.Path.Split('/', '\\').Last();

        private static RunSql Sql(SqlBlock block) => new(block.Dialects, block.Body);

        private static int LineOf(ChangeStatement statement) =>
            statement.Location.LineSpan.Start.Line + 1;
    }
}
