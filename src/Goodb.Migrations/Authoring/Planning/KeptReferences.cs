using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Matching;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The columns that a replay records for what is kept, held against those that the tables have. A reference that is kept
/// after the key of its target changed is recorded with columns that nothing made, and a later <c>drop</c> would fail.
/// </summary>
internal sealed class KeptReferences
{
    private readonly ReplayedSchema _before;
    private readonly NamingConvention _convention;

    public KeptReferences(ReplayedSchema before, NamingConvention convention)
    {
        _before = before;
        _convention = convention;
    }

    /// <summary>What is kept after the migration with other columns than it had before it.</summary>
    public IReadOnlyList<KeptColumn> LostIn(SchemaState after)
    {
        var externals = after
            .Modules.SelectMany(
                x => x.Entities.Where(y => y.IsExternal),
                (module, entity) => QualifiedEntityName.From(module.ModuleName, entity.Name)
            )
            .ToList();

        return
        [
            .. after
                .Columns.Concat(after.Entities.SelectMany(x => x.References))
                .Where(x =>
                    x.Target is { } target && !HasItsColumns(x, externals.Any(target.HasNameOf))
                ),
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
        return earlier is null && isOfAnExternalEntity
            ? columns.Count == kept.Held.Count
                && columns.Select(Stored).All(kept.Held.Select(Stored).Contains)
            : ColumnAlteration.AllowsAll(columns, kept.Held);
    }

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
