using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// A value that becomes a relation over the one column that it has, or a relation that becomes the value of its own
/// column (086). What names the member goes on naming the columns that it named: a relation that shares parts of its key
/// has more than the one, so that the value was <c>relation.part</c>.
/// </summary>
internal sealed class MemberConversion
{
    private readonly string _member;
    private readonly string? _ownPart;
    private readonly IReadOnlyList<ReferenceColumn> _columns;

    private MemberConversion(
        string member,
        string? ownPart,
        IReadOnlyList<ReferenceColumn> columns,
        bool isToRelation
    )
    {
        _member = member;
        _ownPart = ownPart;
        _columns = columns;
        IsToRelation = isToRelation;
    }

    /// <summary>Whether the value becomes a relation, and not the relation a value.</summary>
    public bool IsToRelation { get; }

    /// <summary>Whether the name of the relation stands for several columns, those of the parts that it shares included.</summary>
    public bool SharesParts => _ownPart is not null;

    /// <summary>
    /// The value that becomes a relation; null where the relation has not one column of its own. The key of an entity that
    /// is not there yet is judged once it is.
    /// </summary>
    /// <param name="relation">The relation as it is written.</param>
    /// <param name="columns">Its columns, or null while its target is not there.</param>
    public static MemberConversion? ToRelation(
        ReferenceModel relation,
        IReadOnlyList<ReferenceColumn>? columns
    )
    {
        var own = relation.KeyParts.Where(x => !x.IsShared).ToList();

        // Without a 'by', the key of an entity that is not there yet says the columns once it is.
        var hasOneOfItsOwn = columns is null
            ? own.Count == 1 || !relation.HasExplicitKey
            : columns.Own().Count == 1;

        if (relation.IsAllShared || !hasOneOfItsOwn)
        {
            return null;
        }

        // What names the member has always named the whole of a relation to an entity that is not there yet: a file that a
        // database ran goes on giving what it gave.
        var ownPart =
            columns is not null && relation.KeyParts.Count > 1
                ? PartName.MemberOf(own[0].Part)
                : null;

        return new MemberConversion(relation.Name, ownPart, columns ?? [], isToRelation: true);
    }

    /// <summary>The relation that becomes a value; null where it has not one column of its own.</summary>
    /// <param name="relation">The relation as it was.</param>
    /// <param name="columns">Its columns.</param>
    public static MemberConversion? ToValue(
        ReferenceModel relation,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        columns.Own() is [{ } own] && !relation.IsAllShared
            ? new MemberConversion(
                relation.Name,
                columns.Count > 1 ? own.Part : null,
                columns,
                isToRelation: false
            )
            : null;

    /// <summary>
    /// Whether a rule of the entity reads the member where no part of a relation can be read: a policy, or the call of an
    /// index. It is said in <paramref name="rule"/>.
    /// </summary>
    public bool IsReadWhole(EntityModel entity, out string rule)
    {
        var isInAPolicy = entity.Policies.Any(x =>
            x.Condition.DescendantsAndSelf().OfType<NameExpression>().Any(IsOfTheMember)
        );

        rule = isInAPolicy ? "a policy" : "an index with a call";

        return IsToRelation
            && SharesParts
            && (
                isInAPolicy
                || entity
                    .Indexes.SelectMany(x => x.Members)
                    .Any(x => x.Calls.Any() && x.ReadNames.Contains(_member))
            );
    }

    /// <summary>The entity that has the member, with every rule under the names of after the conversion.</summary>
    public EntityModel Follow(EntityModel entity) =>
        IsToRelation && !SharesParts
            ? entity
            : entity with
            {
                Properties = new EquatableArray<PropertyModel>([
                    .. entity.Properties.Select(x =>
                        x with
                        {
                            Constraints = Follow(x.Constraints),
                            Kept = x.Kept?.With(Follow),
                        }
                    ),
                ]),
                Constraints = Follow(entity.Constraints),
                Indexes = new EquatableArray<IndexModel>([.. entity.Indexes.Select(Follow)]),
                Policies = new EquatableArray<PolicyModel>([
                    .. entity.Policies.Select(x => x with { Condition = Follow(x.Condition) }),
                ]),
            };

    /// <summary>An entity whose <paramref name="reference"/> names the member as a part of the key that it refers to.</summary>
    public EntityModel FollowPart(EntityModel owner, string reference) =>
        owner with
        {
            References = new EquatableArray<ReferenceModel>([
                .. owner.References.Select(x =>
                    x.Name != reference
                        ? x
                        : x with
                        {
                            KeyParts = new EquatableArray<ReferenceByPart>([
                                .. x.KeyParts.Select(part =>
                                    part with
                                    {
                                        Part = NameOf(part.Part),
                                    }
                                ),
                            ]),
                        }
                ),
            ]),
        };

    private EquatableArray<ConstraintModel> Follow(EquatableArray<ConstraintModel> constraints) =>
        new([
            .. constraints.Select(x =>
                x with
                {
                    Targets = new EquatableArray<string>([
                        .. x.Targets.SelectMany(NamesOf).Distinct(),
                    ]),
                    Check = x.Check is null ? null : Follow(x.Check),
                }
            ),
        ]);

    private IndexModel Follow(IndexModel index) =>
        index with
        {
            Members = Follow(index.Members),
            Include = Follow(index.Include),
            Where = index.Where is null ? null : Follow(index.Where),
        };

    // The call of a function takes no part of a relation, so that the rules of an index judge the one that names it.
    private EquatableArray<IndexMember> Follow(EquatableArray<IndexMember> members) =>
        new([
            .. members
                .SelectMany(x =>
                    x.IsExpression
                        ? [x.WithNames(name => IsOfTheMember(name) ? Follow(name) : name)]
                        : NamesOf(x.Name).Select(name => name == x.Name ? x : Named(x, name))
                )
                .GroupBy(x => x.Name)
                .Select(x => x.First()),
        ]);

    private static IndexMember Named(IndexMember member, string name) =>
        member with
        {
            Name = name,
            HeldColumns = new EquatableArray<string>([]),
        };

    // A relation of several columns that a key names whole stands for each of them, in their order.
    private IEnumerable<string> NamesOf(string name) =>
        !IsToRelation && SharesParts && name == _member
            ? _columns.Select(x => x.Holder ?? _member)
            : [NameOf(name)];

    private string NameOf(string name)
    {
        if (IsToRelation)
        {
            return SharesParts && name == _member ? PartName.Of(_member, _ownPart!) : name;
        }

        return PartName.MemberOf(name) == _member && PartName.PartOf(name) is { } part
            ? HolderOf(part)
            : name;
    }

    private string HolderOf(string part) =>
        _columns.FirstOrDefault(x => x.Part == part)?.Holder ?? _member;

    private Expression Follow(Expression expression) =>
        expression is NameExpression name && IsOfTheMember(name)
            ? Follow(name)
            : expression.WithChildren(Follow);

    private bool IsOfTheMember(NameExpression name) => name.Segments[0].Text == _member;

    private NameExpression Follow(NameExpression name)
    {
        var first = name.Segments[0];

        if (IsToRelation)
        {
            return SharesParts
                ? name with
                {
                    Segments = new EquatableArray<NameSegment>([
                        first,
                        new NameSegment(_ownPart!, first.Location),
                        .. name.Segments.Skip(1),
                    ]),
                }
                : name;
        }

        return name.Segments.Count > 1
            ? name with
            {
                Segments = new EquatableArray<NameSegment>([
                    first with
                    {
                        Text = HolderOf(name.Segments[1].Text),
                    },
                    .. name.Segments.Skip(2),
                ]),
            }
            : name;
    }
}
