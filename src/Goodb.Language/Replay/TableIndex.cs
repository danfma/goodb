using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>Which entities are in a table, on either database.</summary>
internal sealed class TableIndex
{
    private readonly Dictionary<string, HashSet<ReplayedEntity>> _holders = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<ReplayedEntity, List<string>> _keys = [];

    /// <summary>Puts the entity in that table, and takes it out of the one it was in.</summary>
    public void Set(ReplayedEntity entity, TableRef table)
    {
        Remove(entity);

        var keys = TableKeys.Of(table).ToList();
        _keys.Add(entity, keys);

        foreach (var key in keys)
        {
            if (!_holders.TryGetValue(key, out var holders))
            {
                holders = [];
                _holders.Add(key, holders);
            }

            holders.Add(entity);
        }
    }

    public void Remove(ReplayedEntity entity)
    {
        if (!_keys.TryGetValue(entity, out var keys))
        {
            return;
        }

        foreach (var key in keys)
        {
            _holders[key].Remove(entity);
        }

        _keys.Remove(entity);
    }

    /// <summary>An entity in <paramref name="table"/> on either database, other than that one.</summary>
    public ReplayedEntity? Holding(TableRef table, ReplayedEntity? other = null) =>
        TableKeys
            .Of(table)
            .SelectMany(x =>
                _holders.TryGetValue(x, out var found) ? found : Enumerable.Empty<ReplayedEntity>()
            )
            .FirstOrDefault(x => x != other);
}
