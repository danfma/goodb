using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Views;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// Every rule of a schema, applied at the end of a migration to what it changed: the references are complete
/// (ORM236), and the entities, their tables and their names are those a schema file could declare, under the numbers
/// that a schema has. What the migrations before it gave was held to them already, so it is not read again, and the
/// time does not grow with the square of the migrations.
/// </summary>
internal sealed class ReplayedSchemaRules
{
    private readonly ReplayedDatabase _database;
    private readonly RelationNames _names;

    // The tables of the live entities as these rules last saw them, to tell two of one table as ORM013 at the end of a
    // migration. The index of the database has them at each statement, the kept ones included.
    private readonly TableIndex _tables;

    // What an entity was to those that refer to it, when the rules last saw it.
    private readonly Dictionary<ReplayedEntity, TargetSignature?> _asTargets = [];

    public ReplayedSchemaRules(ReplayedDatabase database)
    {
        _database = database;
        _tables = new TableIndex(database.Target);
        // Unless PostgreSQL is all there is, a history of SQLite may hold two foreign keys of one name, applied.
        _names = new RelationNames(database.Target, database.Target.IsPostgreSqlAlone());
    }

    /// <summary>Applies the rules, once every statement of <paramref name="migration"/> has been applied.</summary>
    public void Check(ReplayedMigration migration)
    {
        var changed = TakeAffected();

        var live = changed
            .Where(x => !x.IsKept && !x.IsDropped)
            .OrderBy(x => x.Touched.Sequence)
            .ToList();

        CheckReferences(migration, live);

        if (migration.IsRefused)
        {
            return;
        }

        foreach (var entity in live)
        {
            CheckDeclaration(migration, entity);
        }

        CheckReferenceFills(migration);

        if (migration.IsRefused)
        {
            return;
        }

        Register(migration, changed, live);
    }

    /// <summary>
    /// What has the name of a view that keeps its rows, or of an index of it (099), at the end of a migration that these
    /// rules have checked.
    /// </summary>
    public IReadOnlyList<DiagnosticInfo> NamesTakenFrom(IReadOnlyList<ResolvedView> views)
    {
        if (views.All(x => x.Indexes.Count == 0))
        {
            return [];
        }

        // An entity has the owners from zero on. The views are gathered again for each migration.
        static int OwnerOf(int view) => -1 - view;

        var problems = views.SelectMany((x, i) => _names.AddView(OwnerOf(i), x)).ToList();

        for (var i = 0; i < views.Count; i++)
        {
            _names.Remove(OwnerOf(i));
        }

        return problems;
    }

    /// <summary>
    /// The rules that a data statement asks of the schema as it is at its line: the entity it writes, and every one that
    /// it reaches by references, is complete (ORM236). False after reporting why one is not.
    /// </summary>
    public bool CheckReached(ReplayedMigration migration, ReplayedEntity root)
    {
        var reached = ReachedFrom(root);
        var before = migration.Diagnostics.Count(x => x.IsError);
        bool Fits() => migration.Diagnostics.Count(x => x.IsError) == before;

        CheckReferences(migration, reached);

        if (!Fits())
        {
            return false;
        }

        foreach (var entity in reached)
        {
            CheckDeclaration(migration, entity);
        }

        return Fits();
    }

    // A reference that means no entity yet is left to CheckReferences.
    private List<ReplayedEntity> ReachedFrom(ReplayedEntity root)
    {
        var reached = new List<ReplayedEntity> { root };
        var seen = new HashSet<ReplayedEntity>(reached);

        for (var i = 0; i < reached.Count; i++)
        {
            foreach (var reference in EntityColumns.ToOne(reached[i].Model))
            {
                if (
                    _database.References.TargetOf(reached[i], reference.Name) is { } target
                    && seen.Add(target)
                )
                {
                    reached.Add(target);
                }
            }
        }

        return reached;
    }

    // What changed, and those that refer to what became something else to them.
    private List<ReplayedEntity> TakeAffected()
    {
        var changed = new HashSet<ReplayedEntity>(_database.TakeChanged());

        foreach (var entity in changed.ToList())
        {
            var asTarget = AsTarget(entity);

            if (!_asTargets.TryGetValue(entity, out var before) || before != asTarget)
            {
                _asTargets[entity] = asTarget;
                changed.UnionWith(_database.Referrers(entity));
            }
        }

        return changed.OrderBy(x => x.Id).ToList();
    }

    // None for one that is dropped.
    private TargetSignature? AsTarget(ReplayedEntity entity)
    {
        if (entity.IsDropped)
        {
            return null;
        }

        var columns = _database
            .References.TargetsOf(entity, entity.Model)
            .KeyOf(entity.Model, _database.Convention)
            .Columns;

        var key =
            columns.Count > 0
                ? (
                    string.Join(",", columns.Select(x => x.DslType)),
                    string.Join(",", columns.Select(x => x.Column))
                )
                : ((string, string)?)null;

        return new TargetSignature(
            entity.QualifiedName,
            entity.IsKept,
            _database.TableOf(entity),
            key,
            SharedParts(entity)
        );
    }

    // What a reference with 'by (…)' reads of its target beyond the primary key: the primary key and every
    // unconditional 'unique' (member-level and entity-level), with what each of them holds.
    private string SharedParts(ReplayedEntity entity) =>
        string.Join(
            ";",
            UniqueKeys
                .Of(entity.Model)
                .Select(x => string.Join(",", x.Select(y => PartOf(entity, y))))
        );

    // A value is held by one of its type, and a reference by one to the same entity.
    private string PartOf(ReplayedEntity entity, string name)
    {
        var member = PartName.MemberOf(name);

        if (entity.Model.Properties.FirstOrDefault(x => x.Name == member) is { } property)
        {
            return $"{name}:{property.DslType}:{property.IsNullable}";
        }

        var reference = entity.Model.References.FirstOrDefault(x => x.Name == member);
        var target = _database.References.TargetOf(entity, member);

        return $"{name}:{target?.Id}:{reference?.IsRequired}";
    }

    private static void CheckReferences(ReplayedMigration migration, List<ReplayedEntity> live)
    {
        foreach (var entity in live)
        {
            foreach (var reference in EntityColumns.ToOne(entity.Model))
            {
                var target = migration.Reached(entity, reference, out var problem);
                var named = migration.Database.References.Named(entity, reference.TargetEntity);

                if (
                    target is null
                    || !migration.Database.References.Means(entity, reference.TargetEntity, target)
                )
                {
                    // Told at the last statement that had a part in it: the one that moved or replaced the target.
                    migration.Refuse(
                        Latest(entity, target, named),
                        target is null ? problem
                            : named is null ? ReplayedMigration.NotInModule(entity, reference)
                            : $"{entity.Name}.{reference.Name} referred to {target.QualifiedName}, and its name "
                                + $"now means another entity of module '{entity.Module.Name}'; drop or keep the "
                                + "member first."
                    );
                }
                else if (target.IsKept)
                {
                    migration.Refuse(
                        Latest(entity, target),
                        $"{entity.Name}.{reference.Name} refers to {target.Name}, which is kept since "
                            + $"{target.KeptSince}: keep or drop the member too."
                    );
                }
            }
        }
    }

    // The rules of one schema file, over the entity and as much of each target as they read. What is wrong is told at
    // the last statement that touched the entity, or a target that the rule is about, when that one came later.
    private void CheckDeclaration(ReplayedMigration migration, ReplayedEntity entity)
    {
        // The entity comes first. Each says its module, as two of them may have one name (049).
        var placed = _database.References.TargetsOf(entity, entity.Model).Entities;
        var model = placed[0];
        var stubs = placed.Skip(1).Select(x => DeclarationRules.KeyOnly(x, placed)).ToList();
        RefuseCalls(migration, entity);
        RefuseValuesOfKeptModules(migration, entity);

        var sessions = _database.SessionsSeenBy(entity.Module);

        var problems = DeclarationRules.ProblemsOf(
            model,
            stubs,
            _database.Convention,
            sessions,
            _database.Target
        );

        // One that is kept is in the database still.
        if (
            _database.Target.IsPostgreSqlAlone()
            && _database.Extension(NoOverlapRules.Extension) is null
        )
        {
            problems.AddRange(NoOverlapRules.WithoutExtension(model));
        }

        if (problems.Count == 0)
        {
            return;
        }

        // With a target of which nothing can be said: what stays is about the entity alone.
        var sound = stubs.Select(DeclarationRules.WithAPlainKey).ToList();
        var own = DeclarationRules.ProblemsOf(
            model,
            sound,
            _database.Convention,
            sessions,
            _database.Target
        );

        foreach (var problem in problems)
        {
            var about = IsAmong(problem, own)
                ? []
                : stubs
                    .Where(
                        (_, i) =>
                            IsAmong(
                                problem,
                                DeclarationRules.ProblemsOf(
                                    model,
                                    [.. sound.Select((x, j) => i == j ? stubs[i] : x)],
                                    _database.Convention,
                                    sessions,
                                    _database.Target
                                )
                            )
                    )
                    .Select(x => _database.References.Named(entity, $"{x.Module}.{x.Name}")!)
                    .ToList();

            migration.Report(problem with { Location = Latest([entity, .. about]) });
        }
    }

    private void CheckReferenceFills(ReplayedMigration migration)
    {
        foreach (var fill in migration.ReferenceFills.OrderBy(x => x.Value.Location.TextSpan.Start))
        {
            var (owner, member) = fill.Key;
            var reference = owner.Model.References.FirstOrDefault(x => x.Name == member);
            var target = _database.References.TargetOf(owner, member);

            if (reference is null || target is null)
            {
                continue;
            }

            var own = _database
                .References.TargetsOf(owner, owner.Model)
                .ColumnsOf(owner.Model, reference, _database.Convention)
                .Own();

            if (own.Count == 0)
            {
                migration.Refuse(
                    fill.Value.Location,
                    $"{owner.Name}.{member} shares every part of its key and has no column of its own to fill; "
                        + "remove '= …'."
                );
            }
            else if (own.Count > 1)
            {
                migration.Report(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.SeveralColumnsForOneValue,
                        fill.Value.Location,
                        new EquatableArray<string>([
                            $"{owner.Name}.{member} refers to {target.Name}, whose key is of several columns, so "
                                + "no one value fills it; add it optional and fill its columns with SQL",
                        ])
                    )
                );
            }
            else
            {
                var key = new PropertyModel(
                    member,
                    own[0].DslType,
                    EntityKeyProperties.ClrType(own[0].DslType),
                    IsNullable: !reference.IsRequired,
                    IsPrimary: false,
                    IsConcurrency: false
                );

                if (ExistingRowFills.ProblemOf(owner.Name, key, fill.Value) is { } problem)
                {
                    migration.Report(problem);
                }
            }
        }
    }

    private static bool IsAmong(DiagnosticInfo problem, List<DiagnosticInfo> others) =>
        others.Any(x => x.Descriptor == problem.Descriptor && Equals(x.Location, problem.Location));

    // Takes again the tables and the names of what changed, those that are kept first: a new one that takes a name of
    // theirs is then the one reported.
    private void Register(
        ReplayedMigration migration,
        List<ReplayedEntity> changed,
        List<ReplayedEntity> live
    )
    {
        foreach (var entity in changed)
        {
            _names.Remove(entity.Id);
            _tables.Remove(entity);
        }

        foreach (var entity in changed.Where(x => !x.IsDropped))
        {
            // A kept name may have come to where another thing, that did not change, already has it.
            foreach (var problem in Reserve(entity))
            {
                migration.Report(problem with { Location = entity.Touched.Location });
            }
        }

        foreach (var entity in live)
        {
            var table = TableOf(entity);

            if (Sharing(entity, table.Table) is { } shared)
            {
                migration.Report(shared with { Location = entity.Touched.Location });
            }
            // What the database names of an external table is not for this project to take.
            else if (!entity.Model.IsExternal)
            {
                foreach (var problem in _names.Add(entity.Id, entity.Model, table))
                {
                    migration.Report(problem with { Location = entity.Touched.Location });
                }
            }

            _tables.Set(entity, table.Table);
        }
    }

    // A default (066) and an index (101) call a function that the module has at this point of the files, and so does the
    // default of a column that stays.
    private void RefuseCalls(ReplayedMigration migration, ReplayedEntity entity)
    {
        var functions = _database.FunctionsSeenBy(entity.Module);

        // An expression of an index is judged for each function that it calls (106), and is refused once.
        var refusals = _database
            .CallsOf(entity, entity.Name)
            .Select(x => (x.Member, Problem: x.ProblemWith(functions) ?? KeptModuleProblem(x)))
            .Where(x => x.Problem is not null)
            .Distinct();

        foreach (var (member, problem) in refusals)
        {
            migration.Refuse(Latest(entity, entity), $"{entity.Name}.{member}: {problem}.");
        }
    }

    // A value of the session is that of a live module for the same reason (123).
    private void RefuseValuesOfKeptModules(ReplayedMigration migration, ReplayedEntity entity)
    {
        if (entity.IsKept)
        {
            return;
        }

        var refused = SessionReads
            .Of(entity.Model)
            .Where(x => x.Module is { } module && _database.Module(module)?.KeptSince is not null)
            .Distinct();

        foreach (var value in refused)
        {
            migration.Refuse(
                Latest(entity, entity),
                $"'{entity.Name}' reads '{value.Written}', and module '{value.Module}' is kept; restore it first."
            );
        }
    }

    // What a live entity calls stays in the schema: a kept module serves kept tables alone (072).
    private string? KeptModuleProblem(FunctionCall call) =>
        call.Entity.IsKept || _database.Module(call.Module)?.KeptSince is null
            ? null
            : $"module '{call.Module}' is kept; restore it first";

    private Ir.CreateTableStatement TableOf(ReplayedEntity entity)
    {
        var targets = _database.References.TargetsOf(entity, entity.Model);

        return TableLowering.BuildCreateTable(
            targets.Entities[0],
            _database.SchemaOf(entity.Module),
            _database.Convention,
            targets,
            _database.SessionsSeenBy(entity.Module),
            _database.FunctionsSeenBy(entity.Module)
        );
    }

    // The names that stay taken though no statement would create them: those of a kept table, and the 'unique' that
    // stays over a kept column.
    private List<DiagnosticInfo> Reserve(ReplayedEntity entity)
    {
        var table = _database.TableOf(entity);
        var problems = new List<DiagnosticInfo>();

        foreach (var column in _database.ColumnsOf(entity))
        {
            foreach (var unique in column.Uniques)
            {
                problems.AddRange(
                    _names.ReserveUniqueOverKeptColumn(
                        entity.Id,
                        table,
                        unique,
                        column.Parts.Select(x => x.Column),
                        $"the 'unique' of '{entity.Name}' that stays over the kept column '{column.Column}'"
                    )
                );
            }
        }

        if (entity.IsKept)
        {
            problems.AddRange(
                _names.ReserveKeptTable(
                    entity.Id,
                    table,
                    entity.Name,
                    entity.Model.Properties.Any(x => x.IsPrimary),
                    KeptConstraints(entity),
                    KeptIndexes(entity, table)
                )
            );
        }

        return problems;
    }

    // The indexes that the table of a kept entity has.
    private IReadOnlyList<Ir.IndexDef> KeptIndexes(ReplayedEntity entity, Ir.TableRef table) =>
        IndexDefinitions.Of(
            entity.Model,
            table.Name,
            KeptTargets(entity),
            _database.Convention,
            _database.FunctionsSeenBy(entity.Module)
        );

    // What the references of a kept entity held when it was kept, or what they reach now.
    private ReferenceTargets KeptTargets(ReplayedEntity entity)
    {
        var now = _database.References.TargetsOf(entity, entity.Model);

        return entity.Kept is { } left
            ? KeptColumns.TargetsOf(now.Entities, left.References, left.Shared)
            : now;
    }

    // The constraints of a kept entity whose names its table has.
    private List<KeptConstraint> KeptConstraints(ReplayedEntity entity)
    {
        var targets = KeptTargets(entity);
        var kept = new List<KeptConstraint>();
        var position = 0;

        foreach (var (constraint, owner) in entity.Model.Constrained())
        {
            var kind = constraint.Kind switch
            {
                ConstraintKind.Primary => ConstraintIrKind.PrimaryKey,
                ConstraintKind.Unique => ConstraintIrKind.Unique,
                _ => ConstraintIrKind.Check,
            };

            position++;

            if (
                kind != ConstraintIrKind.Check
                || constraint.Kind == ConstraintKind.Check
                || constraint.SqlName is not null
            )
            {
                kept.Add(
                    new KeptConstraint(
                        kind,
                        entity.Model.NameOf(constraint, owner, targets, _database.Convention),
                        CoverageOf(entity.Model, targets, constraint, owner, position),
                        constraint.Database
                    )
                );
            }
        }

        return kept;
    }

    // A key is the one of its table, and a 'unique' is its columns; anything else is a thing of its own.
    private NameCoverage CoverageOf(
        EntityModel entity,
        ReferenceTargets targets,
        ConstraintModel constraint,
        PropertyModel? owner,
        int position
    ) =>
        constraint.Kind switch
        {
            ConstraintKind.Primary => NameCoverage.Key,
            ConstraintKind.Unique when owner is not null => NameCoverage.UniqueOver([
                EntityColumns.ValueColumn(owner, _database.Convention),
            ]),
            ConstraintKind.Unique => NameCoverage.UniqueOver(
                entity.ConstraintColumns(constraint.Targets, targets, _database.Convention)
            ),
            _ => NameCoverage.ItsOwn(position),
        };

    // ORM013 for two live entities that are one table on either database.
    private DiagnosticInfo? Sharing(ReplayedEntity entity, Ir.TableRef table)
    {
        var other = _tables.Holding(table, entity).FirstOrDefault();

        return other is null
            ? null
            : EntityDeclarations
                .SharingATable(
                    [Alone(other), Alone(entity)],
                    _database.Convention,
                    _database.Target
                )
                .FirstOrDefault();
    }

    private static SchemaModel Alone(ReplayedEntity entity) =>
        new(
            entity.Module.Name,
            entity.Module.Path,
            new EquatableArray<EntityModel>([entity.Model]),
            new EquatableArray<DiagnosticInfo>([]),
            entity.Module.Schema
        );

    private static LocationInfo Latest(params ReplayedEntity?[] entities) =>
        entities
            .OfType<ReplayedEntity>()
            .OrderByDescending(x => x.Touched.Sequence)
            .First()
            .Touched.Location!;
}

/// <summary>What the rules of a referring entity depend on in its target.</summary>
internal readonly record struct TargetSignature(
    QualifiedEntityName Name,
    bool IsKept,
    Ir.TableRef Table,
    (string Type, string Column)? Key,
    string Uniques
);
