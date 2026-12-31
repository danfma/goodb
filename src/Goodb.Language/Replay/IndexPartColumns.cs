using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The columns of each part of a reference that the indexes of the live entities name (096), as they were last: once the
/// part leaves the key of its target, nothing else says what the index is called.
/// </summary>
internal sealed class IndexPartColumns
{
    private readonly ReferenceBindings _references;
    private readonly NamingConvention _convention;

    // What changed since the columns were last held.
    private readonly HashSet<ReplayedEntity> _changed = [];

    // What the keys of each entity were when those that refer to it were last looked at.
    private readonly Dictionary<ReplayedEntity, string> _keySignatures = [];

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
    /// The entities whose indexes have other columns to hold than the last time, with the indexes that hold them: those
    /// of what changed since, and of what refers to a key that has other columns, however far. It is asked after each
    /// change, before another one may take a part away.
    /// </summary>
    public IReadOnlyList<(ReplayedEntity Entity, EquatableArray<IndexModel> Indexes)> TakeHeld()
    {
        var held = new List<(ReplayedEntity, EquatableArray<IndexModel>)>();
        var pending = new Queue<ReplayedEntity>(_isNeeded ? _changed : []);
        var seen = new HashSet<ReplayedEntity>(pending);
        _changed.Clear();

        while (pending.Count > 0)
        {
            var entity = pending.Dequeue();

            if (entity.IsDropped)
            {
                _keySignatures.Remove(entity);

                continue;
            }

            var columns = ColumnsOf(entity);

            // What a kept table holds stays as it was, under its former names too.
            if (!entity.IsKept)
            {
                entity.FormerRules.HoldPartColumns(columns);
            }

            if (IndexesHolding(entity, columns) is { } indexes)
            {
                held.Add((entity, indexes));
            }

            var signature = KeySignatureOf(entity, columns);

            if (_keySignatures.TryGetValue(entity, out var before) && before == signature)
            {
                continue;
            }

            _keySignatures[entity] = signature;

            foreach (var referrer in _references.Of(entity).Select(x => x.Owner).Where(seen.Add))
            {
                pending.Enqueue(referrer);
            }
        }

        return held;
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

    // Null when they hold these columns already, or name no part. What a kept table holds stays as it was.
    private static EquatableArray<IndexModel>? IndexesHolding(
        ReplayedEntity entity,
        Dictionary<string, IReadOnlyList<string>> columns
    )
    {
        if (entity.IsKept || !entity.Model.Indexes.Any(x => x.NamesAPart))
        {
            return null;
        }

        var indexes = new EquatableArray<IndexModel>([
            .. entity.Model.Indexes.Select(x => x.HoldingPartColumns(columns)),
        ]);

        return indexes.Equals(entity.Model.Indexes) ? null : indexes;
    }

    // The names and the columns of each key: a part is told by the name of its member.
    private static string KeySignatureOf(
        ReplayedEntity entity,
        Dictionary<string, IReadOnlyList<string>> columns
    )
    {
        return string.Join(
            ";",
            UniqueKeys.Of(entity.Model).Select(key => string.Join(",", key.Select(Signed)))
        );

        string Signed(string name) =>
            columns.TryGetValue(name, out var found) ? $"{name}:{string.Join("+", found)}" : name;
    }
}
