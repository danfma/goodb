using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The rules of an entity as they were written before a relation of them became a value in this migration (086). They
/// name its column by the value from then on, and a file may still take one away by the names that it had: those that
/// were written before the rules followed the member do.
/// </summary>
internal sealed class FormerRules
{
    private readonly List<FormerConstraint> _constraints = [];
    private readonly List<FormerIndex> _indexes = [];

    /// <summary>Takes the rules that a conversion wrote anew, which are in the same order in both.</summary>
    public void Followed(EntityModel was, EntityModel now)
    {
        _constraints.AddRange(
            was.Constraints.Zip(now.Constraints, (x, y) => new FormerConstraint(x, y))
                .Where(x => !x.Was.Equals(x.Now))
        );

        _indexes.AddRange(
            was.Indexes.Zip(now.Indexes, (x, y) => new FormerIndex(x, y))
                .Where(x => !x.Was.Equals(x.Now))
        );
    }

    /// <summary>After a member of the entity took another name, which writes each rule anew.</summary>
    public void Renamed(EntityModel before, EntityModel after, string from, string to)
    {
        var constraints = _constraints
            .Select(x => (x.Was, At: PlaceOf(before.Constraints, x.Now)))
            .Where(x => x.At >= 0)
            .ToList();

        var indexes = _indexes
            .Select(x => (x.Was, At: PlaceOf(before.Indexes, x.Now)))
            .Where(x => x.At >= 0)
            .ToList();

        var former = (
            before with
            {
                Constraints = new EquatableArray<ConstraintModel>([
                    .. constraints.Select(x => x.Was),
                ]),
                Indexes = new EquatableArray<IndexModel>([.. indexes.Select(x => x.Was)]),
            }
        ).Renamed(from, to);

        _constraints.Clear();
        _indexes.Clear();

        _constraints.AddRange(
            constraints.Select(
                (x, i) => new FormerConstraint(former.Constraints[i], after.Constraints[x.At])
            )
        );

        _indexes.AddRange(
            indexes.Select((x, i) => new FormerIndex(former.Indexes[i], after.Indexes[x.At]))
        );
    }

    /// <summary>The entity without the constraints that were such; null where it has none of them.</summary>
    public EntityModel? WithoutConstraints(EntityModel entity, Func<ConstraintModel, bool> wasSuch)
    {
        var removed = _constraints
            .Where(x => PlaceOf(entity.Constraints, x.Now) >= 0 && wasSuch(x.Was))
            .ToList();

        return removed.Count == 0
            ? null
            : entity.WithoutConstraints((x, _) => removed.Any(y => ReferenceEquals(y.Now, x)));
    }

    /// <summary>The entity without the indexes that were such; null where it has none of them.</summary>
    public EntityModel? WithoutIndexes(EntityModel entity, Func<IndexModel, bool> wasSuch)
    {
        var removed = _indexes
            .Where(x => PlaceOf(entity.Indexes, x.Now) >= 0 && wasSuch(x.Was))
            .ToList();

        return removed.Count == 0
            ? null
            : entity.WithoutIndexes(x => removed.Any(y => ReferenceEquals(y.Now, x)));
    }

    // The very rule: another one may say the same, which the file added.
    private static int PlaceOf<T>(IEnumerable<T> rules, T rule)
        where T : class => rules.ToList().FindIndex(x => ReferenceEquals(x, rule));

    private sealed record FormerConstraint(ConstraintModel Was, ConstraintModel Now);

    private sealed record FormerIndex(IndexModel Was, IndexModel Now);
}
