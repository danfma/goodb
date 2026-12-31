using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Matching;
using Goodb.Migrations.Authoring.Writing;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The constraints that a block has to remove and add by themselves, once those that restating and keeping members take
/// away and bring are counted.
/// </summary>
internal sealed class ConstraintChanges
{
    private readonly EntityPair _pair;
    private readonly NamingConvention _convention;

    private ConstraintChanges(
        EntityPair pair,
        NamingConvention convention,
        IReadOnlyList<ComparedConstraint> removed,
        IReadOnlyList<ComparedConstraint> added
    )
    {
        _pair = pair;
        _convention = convention;
        Removed = removed;
        Added = added;
    }

    public IReadOnlyList<ComparedConstraint> Removed { get; }

    public IReadOnlyList<ComparedConstraint> Added { get; }

    /// <summary>
    /// Whether it is the key that members mark, of one or of several: restating them says it, so none of them adds it.
    /// </summary>
    public static bool IsMarkedKey(ComparedConstraint constraint, EntityShape entity) =>
        constraint.Role == ConstraintRole.PrimaryKey
        && (
            constraint.Declaration is not { } declaration
            || !entity.Model.Constraints.Contains(declaration)
        );

    /// <summary>Whether restating the member takes the constraint away: its own, and the unique or key over it alone.</summary>
    public static bool IsTakenBy(
        ComparedConstraint constraint,
        EntityShape entity,
        string member
    ) =>
        IsOfTheMember(constraint, entity, member)
        || (
            constraint.Role is ConstraintRole.PrimaryKey or ConstraintRole.Unique
            && constraint.RestatingMember == member
        );

    /// <summary>Whether it is an annotation of the member in the declaration that the shape comes from.</summary>
    public static bool IsOfTheMember(
        ComparedConstraint constraint,
        EntityShape entity,
        string member
    ) =>
        constraint.RestatingMember == member
        && (
            constraint.Declaration is not { } declaration
            || entity.Model.Properties.Any(x =>
                x.Name == member && x.Constraints.Contains(declaration)
            )
        );

    /// <summary>Whether restating the member says the constraint: a reference restates its whole-reference <c>@unique</c>.</summary>
    public static bool IsRestated(
        ComparedConstraint constraint,
        EntityShape entity,
        string member
    ) =>
        entity.Member(member) is { IsReference: false }
            ? IsTakenBy(constraint, entity, member)
            : constraint.Role == ConstraintRole.Unique
                && constraint.Declaration is { Targets: [var target] }
                && target == member;

    /// <param name="pair">The entity.</param>
    /// <param name="altered">The members that are restated by <c>alter</c>.</param>
    /// <param name="brought">The members that are added or restored.</param>
    /// <param name="convention">The naming convention.</param>
    public static ConstraintChanges Between(
        EntityPair pair,
        IReadOnlyList<MemberShape> altered,
        IReadOnlyList<MemberShape> brought,
        NamingConvention convention
    )
    {
        var standing = Standing(pair, altered);

        var restated = altered
            .Concat(brought)
            .SelectMany(member =>
                pair.Target.ConstraintsOf(member.Name)
                    .Where(x => IsRestated(x, pair.Target, member.Name))
            )
            .ToList();

        var removed = standing
            .Where(x =>
                !pair.Target.Constraints.Any(y => StaysAs(x, y, pair.Target))
                || restated.Any(x.IsSameAs)
            )
            .ToList();

        var present = standing.Except(removed).Concat(restated).ToList();
        var added = Missing(pair.Target, present, [.. altered, .. brought]);

        return new ConstraintChanges(pair, convention, removed, added);
    }

    // What names a part goes on naming it, and the reference may have it no more under the same columns.
    private static bool StaysAs(
        ComparedConstraint before,
        ComparedConstraint after,
        EntityShape target
    ) =>
        before.IsSameAs(after)
        && target.HasParts(before.Declaration?.NamedParts ?? [])
        && (
            before is not { Role: ConstraintRole.Unique, Declaration.Targets: { Count: > 0 } names }
            || after.Declaration is not { Targets: { Count: > 0 } others }
            || target.HasOneMeaningFor(names, others)
        );

    // What keeping a member takes with it, and what restating one does, is not removed again. A key stays until it is
    // removed: none of its members can be kept before.
    private static List<ComparedConstraint> Standing(
        EntityPair pair,
        IReadOnlyList<MemberShape> altered
    )
    {
        var source = pair.Source;
        var gone = pair.Difference.GoneMembers;

        bool IsGone(string member) => gone.Any(x => x.Name == member);

        return source
            .Constraints.Where(x =>
                (x.Role == ConstraintRole.PrimaryKey || !x.NamedMembers.Any(IsGone))
                && !altered.Any(member => IsTakenBy(x, source, member.Name))
                && !(
                    IsMarkedKey(x, source)
                    && !x.Members.Any(IsGone)
                    && altered.Any(y => x.Members.Contains(y.Name))
                )
            )
            .ToList();
    }

    // A key that its members say is added with them.
    private static List<ComparedConstraint> Missing(
        EntityShape target,
        IReadOnlyList<ComparedConstraint> present,
        IReadOnlyList<MemberShape> written
    ) =>
        target
            .Constraints.Where(x =>
                !present.Any(x.IsSameAs)
                && !(IsMarkedKey(x, target) && x.Members.All(y => written.Any(z => z.Name == y)))
            )
            .ToList();

    /// <summary>Whether <c>remove</c> has to say its name, since what it is over does not tell it.</summary>
    public bool IsRemovedByName(ComparedConstraint constraint) =>
        constraint.Role switch
        {
            ConstraintRole.PrimaryKey => false,
            ConstraintRole.Unique => HasTwin(constraint),
            _ => true,
        };

    /// <summary>What <c>remove</c> names it by.</summary>
    /// <param name="constraint">The constraint.</param>
    /// <param name="name">The name that it has where the removal stands.</param>
    public string RemovalOf(ComparedConstraint constraint, string name)
    {
        // As it is declared: 'reference.part' is told by the names, not by the columns.
        var members = string.Join(
            ", ",
            constraint.Declaration is { Targets.Count: > 0 } written
                ? written.Targets
                : constraint.Members
        );

        return constraint.Role switch
        {
            ConstraintRole.PrimaryKey => $"primary({members})",
            ConstraintRole.Unique => IsRemovedByName(constraint)
                ? $"unique({members}, name: {GoodbqlText.Quoted(name)})"
                : $"unique({members})",
            _ => $"{CheckOf(constraint)}(name: {GoodbqlText.Quoted(name)})",
        };
    }

    // That of one database is removed for that one alone (061).
    private static string CheckOf(ComparedConstraint constraint) =>
        constraint.Declaration is { } declaration
            ? DeclarationText.RuleNameOf(declaration)
            : "check";

    /// <summary>The name that it has once the table has the one that the project gives it.</summary>
    public string NameOf(ComparedConstraint constraint) =>
        _pair.Source.HasTableOf(_pair.Target)
            ? constraint.DatabaseName
            : NameWith(constraint, _pair.Source.Targets);

    /// <summary>The same, where the references of the entity reach <paramref name="targets"/>.</summary>
    public string NameWith(ComparedConstraint constraint, ReferenceTargets targets)
    {
        if (constraint.Declaration is not { SqlName: null } declaration)
        {
            return constraint.DatabaseName;
        }

        var renamed = _pair.Source.Model with
        {
            NameOverride = _pair.Target.Model.NameOverride,
            SchemaOverride = _pair.Target.Model.SchemaOverride,
        };

        var owner = renamed.Properties.FirstOrDefault(x => x.Constraints.Contains(declaration));

        return renamed.NameOf(declaration, owner, targets, _convention);
    }

    private bool HasTwin(ComparedConstraint constraint) =>
        _pair.Source.Constraints.Count(x =>
            x.Role == ConstraintRole.Unique && x.Members.Equals(constraint.Members)
        ) > 1;

    /// <summary>What <c>remove</c> names a constraint by, as it is declared.</summary>
    /// <param name="constraint">The constraint.</param>
    /// <param name="name">The name that the database has for it.</param>
    public static string RemovalOf(ConstraintModel constraint, string name)
    {
        var members = string.Join(", ", constraint.Targets);

        return constraint switch
        {
            { Kind: ConstraintKind.Primary } => $"primary({members})",
            { Kind: ConstraintKind.Check } =>
                $"{DeclarationText.RuleNameOf(constraint)}(name: {GoodbqlText.Quoted(name)})",
            { SqlName: not null } => $"unique({members}, name: {GoodbqlText.Quoted(name)})",
            _ => $"unique({members})",
        };
    }
}
