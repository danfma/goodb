using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The rules of an entity as they were written before a relation of them became a value in a migration (086). They name
/// its column by the value from then on, and the file may still take one away by the names that it had: those that were
/// written before the rules followed the member do.
/// </summary>
internal sealed class FormerRules
{
    private List<Former<ConstraintModel>> _constraints = [];
    private List<Former<IndexModel>> _indexes = [];

    /// <summary>Takes the rules that a conversion wrote anew.</summary>
    public void Followed(EntityModel was, EntityModel now)
    {
        _constraints = Followed(_constraints, was.Constraints, now.Constraints);
        _indexes = Followed(_indexes, was.Indexes, now.Indexes);
    }

    /// <summary>
    /// After any change of the entity: a rule that was written anew in its place is the same rule, as where a member
    /// that it names is renamed.
    /// </summary>
    public void Changed(EntityModel before, EntityModel after)
    {
        _constraints = Changed(_constraints, before.Constraints, after.Constraints);
        _indexes = Changed(_indexes, before.Indexes, after.Indexes);
    }

    /// <summary>Gives the former names what a rename gives to those that the rules of the entity have.</summary>
    public void Rename(EntityModel entity, Func<EntityModel, EntityModel> renamed)
    {
        var former = renamed(
            entity with
            {
                Constraints = new EquatableArray<ConstraintModel>([
                    .. _constraints.Select(x => x.Was),
                ]),
                Indexes = new EquatableArray<IndexModel>([.. _indexes.Select(x => x.Was)]),
            }
        );

        _constraints = [.. _constraints.Select((x, i) => x with { Was = former.Constraints[i] })];
        _indexes = [.. _indexes.Select((x, i) => x with { Was = former.Indexes[i] })];
    }

    /// <summary>Has the former indexes hold the columns of the parts that they name, as those of the entity do (096).</summary>
    public void HoldPartColumns(Dictionary<string, IReadOnlyList<string>> columns) =>
        _indexes = [.. _indexes.Select(x => x with { Was = x.Was.HoldingPartColumns(columns) })];

    /// <summary>Those of the constraints that the entity still has, as they were, that were such.</summary>
    public IEnumerable<ConstraintModel> Constraints(
        EntityModel entity,
        Func<ConstraintModel, bool> wasSuch
    ) =>
        _constraints
            .Where(x => PlaceOf(entity.Constraints, x.Now) >= 0 && wasSuch(x.Was))
            .Select(x => x.Was);

    /// <summary>The entity without the constraints that were such; null where it has none of them.</summary>
    public EntityModel? WithoutConstraints(EntityModel entity, Func<ConstraintModel, bool> wasSuch)
    {
        var removed = Such(_constraints, entity.Constraints, wasSuch);

        return removed.Count == 0
            ? null
            : entity.WithoutConstraints((x, _) => PlaceOf(removed, x) >= 0);
    }

    /// <summary>The entity without the indexes that were such; null where it has none of them.</summary>
    public EntityModel? WithoutIndexes(EntityModel entity, Func<IndexModel, bool> wasSuch)
    {
        var removed = Such(_indexes, entity.Indexes, wasSuch);

        return removed.Count == 0 ? null : entity.WithoutIndexes(x => PlaceOf(removed, x) >= 0);
    }

    // Both are in one order. A rule that two conversions wrote anew keeps the names that it had before the first.
    private static List<Former<T>> Followed<T>(
        List<Former<T>> rules,
        EquatableArray<T> was,
        EquatableArray<T> now
    )
        where T : class, IEquatable<T>
    {
        var known = rules.Select(x => x.Now).ToList();

        return
        [
            .. Changed(rules, was, now),
            .. was.Zip(now, (x, y) => new Former<T>(x, y))
                .Where(x => !x.Was.Equals(x.Now) && PlaceOf(known, x.Was) < 0),
        ];
    }

    private static List<Former<T>> Changed<T>(
        List<Former<T>> rules,
        EquatableArray<T> before,
        EquatableArray<T> after
    )
        where T : class, IEquatable<T>
    {
        // A change that takes a rule away, or brings one, leaves the others as they are.
        if (rules.Count == 0 || before.Count != after.Count)
        {
            return rules;
        }

        return
        [
            .. rules.Select(x =>
                PlaceOf(before, x.Now) is >= 0 and var at && PlaceOf(after, x.Now) < 0
                    ? x with
                    {
                        Now = after[at],
                    }
                    : x
            ),
        ];
    }

    private static List<T> Such<T>(
        List<Former<T>> rules,
        EquatableArray<T> present,
        Func<T, bool> wasSuch
    )
        where T : class, IEquatable<T> =>
        [.. rules.Where(x => PlaceOf(present, x.Now) >= 0 && wasSuch(x.Was)).Select(x => x.Now)];

    // The very rule: another one may say the same, which the file added.
    private static int PlaceOf<T>(IEnumerable<T> rules, T rule)
        where T : class => rules.ToList().FindIndex(x => ReferenceEquals(x, rule));

    private sealed record Former<T>(T Was, T Now);
}
