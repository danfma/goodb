using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The columns that a replay records for what is kept, held against those that the tables have. A reference that is kept
/// after the key of its target changed is recorded with columns that nothing made, and a later <c>drop</c> or
/// <c>restore</c> would fail.
/// </summary>
internal sealed class KeptReferences
{
    private readonly ReplayedSchema _before;
    private readonly IReadOnlyList<ReplayStep> _migration;
    private readonly NamingConvention _convention;

    /// <param name="before">What the migrations give before the one that is judged.</param>
    /// <param name="migration">The steps of that one.</param>
    /// <param name="convention">The naming convention of the project.</param>
    public KeptReferences(
        ReplayedSchema before,
        IReadOnlyList<ReplayStep> migration,
        NamingConvention convention
    )
    {
        _before = before;
        _migration = migration;
        _convention = convention;
    }

    /// <summary>What is kept after the migration with other columns than its table has.</summary>
    public IReadOnlyList<KeptColumn> LostIn(SchemaState after)
    {
        var references = after
            .Columns.Select(x => (Entity: IdOf(x, after), Kept: x))
            .Concat(
                after.Entities.SelectMany(
                    x => x.References,
                    (x, kept) => (Entity: x.Id, Kept: kept)
                )
            )
            .Where(x => x.Kept.Target is not null)
            .ToList();

        if (references.Count == 0)
        {
            return [];
        }

        var retyped = RetypedByADeclaration();

        return
        [
            .. references
                .Where(x =>
                    !HasItsColumns(x.Kept)
                    || x.Kept.Held.Any(y => retyped.Contains((x.Entity, y.Column)))
                )
                .Select(x => x.Kept),
        ];
    }

    // One that came back before it left took the types of the key, by the rules of 'alter', and the columns that refer to a
    // table of the project follow its key.
    private bool HasItsColumns(KeptColumn kept) =>
        (KeptBefore(kept)?.Held ?? LiveBefore(kept)) is not { } columns
        || ColumnAlteration.AllowsAll(columns, kept.Held);

    // The columns that take another type where an entity is declared whole, 'external' or 'adopt', which runs nothing. They
    // are of what refers to it, also through the keys of others.
    private HashSet<(int Entity, string Column)> RetypedByADeclaration() =>
        [
            .. _migration
                .Index()
                .Where(x => x.Item.Statement is CreateEntity { Origin: not EntityOrigin.Created })
                .SelectMany(x => RetypedIn(TablesAroundStep.Of(_migration, x.Index, _convention))),
        ];

    private static IEnumerable<(int Entity, string Column)> RetypedIn(TablesAroundStep tables) =>
        from after in tables.After
        join before in tables.Before on after.Id equals before.Id
        from column in after.Columns
        where
            before.Columns.Any(x =>
                x.Definition.Name == column.Definition.Name
                && x.Definition.Stored != column.Definition.Stored
            )
        select (after.Id, column.Definition.Name);

    // The entity that the column is of, live or kept.
    private static int IdOf(KeptColumn kept, SchemaState after) =>
        after
            .Identities.Where(x => x.Module == kept.Module && x.Entity == kept.Entity)
            .Select(x => x.Id)
            .Concat(
                after
                    .Entities.Where(x => x.Module == kept.Module && x.Entity.Name == kept.Entity)
                    .Select(x => x.Id)
            )
            .First();

    private KeptColumn? KeptBefore(KeptColumn kept) =>
        _before
            .KeptColumnsOf(kept.Module, kept.Entity)
            .Concat(_before.Kept(kept.Module, kept.Entity)?.References ?? [])
            .FirstOrDefault(x => x.Member == kept.Member && x.Target is not null);

    private IReadOnlyList<ReferenceColumn>? LiveBefore(KeptColumn kept)
    {
        if (_before.Live.Entity(kept.Module, kept.Entity) is not { } entity)
        {
            return null;
        }

        return
            EntityColumns.ToOne(entity.Model).FirstOrDefault(x => x.Name == kept.Member)
                is { } reference
            ? entity.Targets.ColumnsOf(entity.Model, reference, _convention)
            : null;
    }
}
