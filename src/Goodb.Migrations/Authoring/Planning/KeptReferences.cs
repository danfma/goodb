using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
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
            .Columns.Where(x => x.Target is not null)
            .Select(x => (Entity: IdOf(x, after), Kept: x))
            .Concat(
                after.Entities.SelectMany(
                    x => x.References,
                    (x, kept) => (Entity: x.Id, Kept: kept)
                )
            )
            .ToList();

        if (references.Count == 0)
        {
            return [];
        }

        var externals = after
            .Modules.SelectMany(
                x => x.Entities.Where(y => y.IsExternal),
                (module, entity) => QualifiedEntityName.From(module.ModuleName, entity.Name)
            )
            .ToList();

        var retyped = RetypedInTheReplayAlone();

        return
        [
            .. references
                .Where(x =>
                    x.Kept.Target is { } target
                    && (
                        !HasItsColumns(x.Kept, externals.Any(target.HasNameOf))
                        || x.Kept.Held.Any(y => retyped.Contains((x.Entity, y.Column)))
                    )
                )
                .Select(x => x.Kept),
        ];
    }

    private bool HasItsColumns(KeptColumn kept, bool isOfAnExternalEntity)
    {
        var earlier = KeptBefore(kept)?.Held;

        if ((earlier ?? LiveBefore(kept)) is not { } columns)
        {
            return true;
        }

        // One that came back before it left took the types of the key, by the rules of 'alter', and the columns that
        // refer to a table of the project follow its key. Nothing alters those that refer to another table.
        // This is stricter than the tables are: it asks neither which database the project has, nor whether the key of the
        // external entity follows one of the project.
        return earlier is null && isOfAnExternalEntity
            ? columns.Count == kept.Held.Count
                && columns.Select(Stored).All(kept.Held.Select(Stored).Contains)
            : ColumnAlteration.AllowsAll(columns, kept.Held);
    }

    // A statement that says what a table is, 'external' or 'adopt', runs nothing. So the columns to which it gives another
    // type keep theirs in the database: those of what refers to the entity, also through the keys of others.
    private HashSet<(int Entity, string Column)> RetypedInTheReplayAlone() =>
        [
            .. _migration
                .Index()
                .Where(x => x.Item.Statement is CreateEntity { MakesTheTable: false })
                .SelectMany(x => RetypedIn(TablesAroundStep.Of(_migration, x.Index, _convention))),
        ];

    private IEnumerable<(int Entity, string Column)> RetypedIn(TablesAroundStep tables) =>
        from after in tables.After
        join before in tables.Before on after.Id equals before.Id
        from column in after.Columns
        where
            before.Columns.Any(x =>
                x.Definition.Name == column.Definition.Name
                && IsOfAnotherType(x.Definition, column.Definition)
            )
        select (after.Id, column.Definition.Name);

    // In a database of the project: an 'Int' and a 'Long' are one type of SQLite.
    private bool IsOfAnotherType(ColumnDef before, ColumnDef after) =>
        DialectRenderers
            .Of(_before.Target)
            .Any(x => x.ColumnTypeName(before) != x.ColumnTypeName(after));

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

    private static (string, StoredType, TypeSize?) Stored(ReferenceColumn column) =>
        (column.Column, column.Stored, column.Size);
}
