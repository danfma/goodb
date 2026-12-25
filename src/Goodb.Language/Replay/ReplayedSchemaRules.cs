using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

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
    private readonly RelationNames _names = new();

    private readonly Dictionary<string, HashSet<ReplayedEntity>> _tables = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<ReplayedEntity, List<string>> _tablesOf = [];

    // What an entity was to those that refer to it, when the rules last saw it.
    private readonly Dictionary<ReplayedEntity, string> _asTargets = [];

    public ReplayedSchemaRules(ReplayedDatabase database) => _database = database;

    /// <summary>Applies the rules, once every statement of <paramref name="migration"/> has been applied.</summary>
    public void Check(ReplayedMigration migration)
    {
        var changed = Changed(migration);

        var live = changed
            .Where(x => !x.IsKept && !x.IsDropped)
            .OrderBy(x => x.Touched.Sequence)
            .ToList();

        CheckReferences(migration, live);

        if (migration.Diagnostics.Count > 0)
        {
            return;
        }

        foreach (var entity in live)
        {
            CheckDeclaration(migration, entity);
        }

        CheckReferenceFills(migration);

        if (migration.Diagnostics.Count > 0)
        {
            return;
        }

        Register(migration, changed, live);
    }

    // What changed, and those that refer to what became something else to them.
    private List<ReplayedEntity> Changed(ReplayedMigration migration)
    {
        var changed = new HashSet<ReplayedEntity>(_database.Changed);
        changed.UnionWith(migration.Bindings.Keys.Select(x => x.Owner));
        _database.Changed.Clear();

        foreach (var entity in changed.ToList())
        {
            var asTarget = AsTarget(entity);

            if (!_asTargets.TryGetValue(entity, out var before) || before != asTarget)
            {
                _asTargets[entity] = asTarget;
                changed.UnionWith(_database.Referrers(entity.Module, entity.Name));
            }
        }

        return changed.OrderBy(x => x.Id).ToList();
    }

    private string AsTarget(ReplayedEntity entity)
    {
        if (entity.IsDropped)
        {
            return "dropped";
        }

        var table = _database.TableOf(entity);

        var key = EntityColumns.SingleKey(entity.Model) is { } member
            ? $"{member.DslType} {EntityColumns.ValueColumn(member, _database.Convention)}"
            : "none";

        return $"{entity.QualifiedName}\0{entity.IsKept}\0{table.Schema}\0{table.Name}\0{key}";
    }

    private static void CheckReferences(ReplayedMigration migration, List<ReplayedEntity> live)
    {
        foreach (var entity in live)
        {
            foreach (var reference in EntityColumns.ToOne(entity.Model))
            {
                var target = migration.Reached(entity, reference, out var problem);

                if (target is null)
                {
                    // Told at the last statement that had a part in it: the one that moved or replaced the target.
                    migration.Bindings.TryGetValue((entity, reference.Name), out var bound);
                    entity.Module.Entities.TryGetValue(reference.TargetEntity, out var named);
                    migration.Refuse(Latest(entity, bound, named), problem);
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

    // The rules of one schema file, over the entity and as much of each target as they read.
    private void CheckDeclaration(ReplayedMigration migration, ReplayedEntity entity)
    {
        var targets = Targets(entity);

        var stubs = targets.Where(x => x != entity).Select(x => KeyOnly(x.Model)).ToList();

        var problems = SchemaValidator
            .Validate([entity.Model, .. stubs], _database.Convention)
            .Except(SchemaValidator.Validate(stubs, _database.Convention))
            .Concat(ColumnNameRules.FindSystemColumns(entity.Model, _database.Convention))
            .Concat(ColumnNameRules.FindColumnCollisions(entity.Model, _database.Convention));

        var location = targets
            .Append(entity)
            .OrderByDescending(x => x.Touched.Sequence)
            .First()
            .Touched.Location;

        foreach (var problem in problems.ToList())
        {
            migration.Report(problem with { Location = location });
        }
    }

    private static void CheckReferenceFills(ReplayedMigration migration)
    {
        foreach (var fill in migration.ReferenceFills.OrderBy(x => x.Value.Location.TextSpan.Start))
        {
            var (owner, member) = fill.Key;
            var reference = owner.Model.References.FirstOrDefault(x => x.Name == member);

            if (
                reference is not null
                && owner.Module.Entities.TryGetValue(reference.TargetEntity, out var target)
                && EntityColumns.SingleKey(target.Model) is { } key
                && EntityAlteration.FillProblem(owner.Name, key with { Name = member }, fill.Value)
                    is { } problem
            )
            {
                migration.Report(problem);
            }
        }
    }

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
            Unregister(entity);
        }

        foreach (var entity in changed.Where(x => !x.IsDropped))
        {
            Reserve(entity);
        }

        foreach (var entity in live)
        {
            var table = TableOf(entity);

            if (Sharing(entity, table.Table) is { } shared)
            {
                migration.Report(shared with { Location = entity.Touched.Location });
            }
            else
            {
                foreach (var problem in _names.Add(entity.Id, entity.Model, table))
                {
                    migration.Report(problem with { Location = entity.Touched.Location });
                }
            }

            File(entity, table.Table);
        }
    }

    private Ir.CreateTableStatement TableOf(ReplayedEntity entity) =>
        TableLowering.BuildCreateTable(
            entity.Model,
            _database.SchemaOf(entity.Module),
            _database.Convention,
            [entity.Model, .. Targets(entity).Where(x => x != entity).Select(x => x.Model)]
        );

    // The names that stay taken though no statement would create them: those of a kept table, and the 'unique' that
    // stays over a kept column.
    private void Reserve(ReplayedEntity entity)
    {
        var table = _database.TableOf(entity);

        foreach (var column in _database.ColumnsOf(entity))
        {
            if (column.Unique is { } unique)
            {
                _names.Reserve(
                    entity.Id,
                    table,
                    unique,
                    isIndex: true,
                    $"the 'unique' of '{entity.Name}' that stays over the kept column '{column.Column}'"
                );
            }
        }

        if (!entity.IsKept)
        {
            return;
        }

        var description = $"a constraint of the kept '{entity.Name}'";

        _names.Reserve(
            entity.Id,
            table,
            table.Name,
            isIndex: true,
            $"the table of the kept '{entity.Name}'"
        );

        if (entity.Model.Properties.Any(x => x.IsPrimary))
        {
            _names.Reserve(
                entity.Id,
                table,
                ConstraintNames.OfColumnKey(table.Name),
                isIndex: true,
                description
            );
        }

        foreach (var (constraint, owner) in entity.Model.Constrained())
        {
            if (constraint.Kind is ConstraintKind.Unique or ConstraintKind.Primary)
            {
                var name = entity.Model.NameOf(constraint, owner, _database.Convention);
                _names.Reserve(entity.Id, table, name, isIndex: true, description);
            }
            else if (constraint.Kind == ConstraintKind.Check || constraint.SqlName is not null)
            {
                var name = entity.Model.NameOf(constraint, owner, _database.Convention);
                _names.Reserve(entity.Id, table, name, isIndex: false, description);
            }
        }
    }

    // ORM013 for two live entities that are one table on either database.
    private DiagnosticInfo? Sharing(ReplayedEntity entity, Ir.TableRef table)
    {
        var other = TableKeys
            .Of(table)
            .SelectMany(x =>
                _tables.TryGetValue(x, out var found) ? found : Enumerable.Empty<ReplayedEntity>()
            )
            .FirstOrDefault(x => x != entity);

        return other is null
            ? null
            : EntityDeclarations
                .SharingATable([Alone(other), Alone(entity)], _database.Convention)
                .FirstOrDefault();
    }

    private void File(ReplayedEntity entity, Ir.TableRef table)
    {
        var keys = TableKeys.Of(table).ToList();
        _tablesOf[entity] = keys;

        foreach (var key in keys)
        {
            if (!_tables.TryGetValue(key, out var holders))
            {
                holders = [];
                _tables.Add(key, holders);
            }

            holders.Add(entity);
        }
    }

    private void Unregister(ReplayedEntity entity)
    {
        _names.Remove(entity.Id);

        if (!_tablesOf.TryGetValue(entity, out var keys))
        {
            return;
        }

        foreach (var key in keys)
        {
            _tables[key].Remove(entity);
        }

        _tablesOf.Remove(entity);
    }

    private static List<ReplayedEntity> Targets(ReplayedEntity entity) =>
        EntityColumns
            .ToOne(entity.Model)
            .Select(x => x.TargetEntity)
            .Distinct()
            .Select(x => entity.Module.Entities[x])
            .ToList();

    private static SchemaModel Alone(ReplayedEntity entity) =>
        new(
            entity.Module.Name,
            entity.Module.Path,
            new EquatableArray<EntityModel>([entity.Model]),
            new EquatableArray<DiagnosticInfo>([]),
            entity.Module.Schema
        );

    // What the rules of a referring entity read of its target: its name and its key.
    private static EntityModel KeyOnly(EntityModel target)
    {
        var key = EntityColumns.KeyMemberNames(target);

        return target with
        {
            Properties = new EquatableArray<PropertyModel>([
                .. target.Properties.Where(x => key.Contains(x.Name)),
            ]),
            References = new EquatableArray<ReferenceModel>([
                .. target.References.Where(x => key.Contains(x.Name)),
            ]),
            Constraints = new EquatableArray<ConstraintModel>([
                .. target.Constraints.Where(x => x.Kind == ConstraintKind.Primary),
            ]),
        };
    }

    private static LocationInfo Latest(params ReplayedEntity?[] entities) =>
        entities
            .OfType<ReplayedEntity>()
            .OrderByDescending(x => x.Touched.Sequence)
            .First()
            .Touched.Location!;
}
