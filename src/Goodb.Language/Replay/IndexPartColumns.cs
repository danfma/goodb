using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// Leaves in the indexes of the live entities the columns of each part of a reference that they name (096): once the part
/// leaves the key of its target, nothing else says what the index is called.
/// </summary>
internal sealed class IndexPartColumns
{
    private readonly ReferenceBindings _references;
    private readonly NamingConvention _convention;

    // What changed since the columns were last held.
    private readonly HashSet<ReplayedEntity> _changed = [];

    // The columns that the keys of each entity had when those that refer to it were last looked at.
    private readonly Dictionary<ReplayedEntity, string> _keys = [];

    // Whether any index ever named a part: most schemas have none, and pay nothing for it.
    private bool _isNeeded;

    public IndexPartColumns(ReferenceBindings references, NamingConvention convention)
    {
        _references = references;
        _convention = convention;
    }

    public void Changed(ReplayedEntity entity)
    {
        _isNeeded |= entity.Model.Indexes.Any(x => x.NamesAPart);
        _changed.Add(entity);
    }

    /// <summary>
    /// Holds the columns as they are now, of what changed since the last time and of what refers to a key that has other
    /// columns, however far. It is asked after each change, before another one may take a part away.
    /// </summary>
    public void Hold()
    {
        var pending = new Queue<ReplayedEntity>(_isNeeded ? _changed : []);
        var seen = new HashSet<ReplayedEntity>(pending);
        _changed.Clear();

        while (pending.Count > 0)
        {
            var entity = pending.Dequeue();

            if (entity.IsDropped)
            {
                _keys.Remove(entity);

                continue;
            }

            HoldOf(entity);

            if (!HasOtherKeys(entity))
            {
                continue;
            }

            foreach (var referrer in _references.Of(entity).Select(x => x.Owner).Where(seen.Add))
            {
                pending.Enqueue(referrer);
            }
        }
    }

    private void HoldOf(ReplayedEntity entity)
    {
        if (entity.IsKept || !entity.Model.Indexes.Any(x => x.NamesAPart))
        {
            return;
        }

        var columns = ColumnsOf(entity);

        entity.Model = entity.Model with
        {
            Indexes = new EquatableArray<IndexModel>([
                .. entity.Model.Indexes.Select(x => x.HoldingPartColumns(columns)),
            ]),
        };
    }

    private bool HasOtherKeys(ReplayedEntity entity)
    {
        var columns = ColumnsOf(entity);

        // With the names too: a part is told by that of the member.
        var keys = string.Join(
            ";",
            UniqueKeys
                .Of(entity.Model)
                .Select(key =>
                    string.Join(
                        ",",
                        key.Select(x =>
                            columns.TryGetValue(x, out var held)
                                ? $"{x}:{string.Join("+", held)}"
                                : x
                        )
                    )
                )
        );

        if (_keys.TryGetValue(entity, out var before) && before == keys)
        {
            return false;
        }

        _keys[entity] = keys;

        return true;
    }

    private Dictionary<string, IReadOnlyList<string>> ColumnsOf(ReplayedEntity entity)
    {
        var targets = _references.TargetsOf(entity, entity.Model);

        return EntityColumns.ColumnsByMember(
            entity.Model,
            x => targets.ColumnsOf(entity.Model, x, _convention),
            _convention
        );
    }
}
