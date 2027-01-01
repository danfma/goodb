using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Collections;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The members and constraints of an <see cref="EntityModel"/>, and what becomes of them by a change.</summary>
internal static class MemberDeclarations
{
    public static bool Has(this EntityModel entity, string member) =>
        entity.Properties.Any(x => x.Name == member)
        || entity.References.Any(x => x.Name == member)
        || entity.HasTableCollection(member);

    public static bool HasTableCollection(this EntityModel entity, string member) =>
        entity.Collections.Any(x => x.Name == member);

    /// <summary>The columns of a member that the entity has: several for a reference to a key of several.</summary>
    public static IReadOnlyList<string> ColumnsOf(
        this EntityModel entity,
        string member,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        entity.Properties.FirstOrDefault(x => x.Name == member) is { } property
            ? [EntityColumns.ValueColumn(property, convention)]
            :
            [
                .. targets
                    .ColumnsOf(entity, entity.References.First(x => x.Name == member), convention)
                    .Own()
                    .Select(x => x.Column),
            ];

    /// <summary>
    /// The columns of a constraint over members: a reference stands for every column it is held by, those it shares
    /// included, and a column that two of them bring is one. A name that is no member stands for itself.
    /// </summary>
    public static IReadOnlyList<string> ConstraintColumns(
        this EntityModel entity,
        IEnumerable<string> members,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var columns = EntityColumns.ColumnsByMember(
            entity,
            x => targets.ColumnsOf(entity, x, convention),
            convention
        );

        return
        [
            .. members
                .SelectMany(x => columns.TryGetValue(x, out var held) ? held : [x])
                .Distinct(),
        ];
    }

    /// <summary>The column of every value member, and those of every reference that no other member holds.</summary>
    public static IEnumerable<(string Member, string Column)> OwnColumnsByMember(
        this EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    ) =>
        entity
            .Properties.Select(x => (x.Name, EntityColumns.ValueColumn(x, convention)))
            .Concat(
                entity.References.SelectMany(
                    x => targets.ColumnsOf(entity, x, convention).Own(),
                    (x, column) => (x.Name, column.Column)
                )
            );

    /// <summary>The first member that has one of the columns, on either database, if any.</summary>
    public static (string? Member, string? Column) HolderOf(
        this EntityModel entity,
        IReadOnlyList<string> columns,
        ReferenceTargets targets,
        NamingConvention convention,
        TargetDatabase database
    )
    {
        foreach (var (member, column) in entity.OwnColumnsByMember(targets, convention))
        {
            if (columns.Any(x => IsSameColumn(x, column, database)))
            {
                return (member, column);
            }
        }

        return (null, null);
    }

    /// <summary>Whether two columns of a table are one on a database of the project.</summary>
    public static bool IsSameColumn(string one, string other, TargetDatabase database) =>
        SqliteNameComparer.Instance.Equals(
            ConstraintNames.AsKept(one, database),
            ConstraintNames.AsKept(other, database)
        );

    /// <summary>
    /// Whether two constraints of a table are one: a migration finds one by what PostgreSQL keeps of its name, on
    /// either database.
    /// </summary>
    public static bool IsSameName(string one, string other) =>
        SqliteNameComparer.Instance.Equals(
            ConstraintNames.AsStored(one),
            ConstraintNames.AsStored(other)
        );

    public static EntityModel With(this EntityModel entity, ParsedMember member) =>
        member switch
        {
            ValueMember value => entity with
            {
                Properties = Replaced(entity.Properties, value.Property, x => x.Name),
                References = Without(entity.References, x => x.Name == member.Name),
            },
            ReferenceMember reference => entity with
            {
                References = Replaced(entity.References, reference.Reference, x => x.Name),
                Properties = Without(entity.Properties, x => x.Name == member.Name),
                Constraints =
                    reference.Constraints.Count == 0
                        ? entity.Constraints
                        : new EquatableArray<ConstraintModel>([
                            .. entity.Constraints,
                            .. reference.Constraints,
                        ]),
            },
            TableCollectionMember collection => entity with
            {
                Collections = Replaced(entity.Collections, collection.Collection, x => x.Name),
            },
            _ => entity,
        };

    public static EntityModel WithoutMember(this EntityModel entity, string member) =>
        entity with
        {
            Properties = Without(entity.Properties, x => x.Name == member),
            References = Without(entity.References, x => x.Name == member),
            Collections = Without(entity.Collections, x => x.Name == member),
        };

    public static EntityModel WithConstraint(this EntityModel entity, ConstraintModel added) =>
        entity with
        {
            Constraints = new EquatableArray<ConstraintModel>([.. entity.Constraints, added]),
        };

    public static EntityModel WithIndexes(this EntityModel entity, IEnumerable<IndexModel> added) =>
        entity with
        {
            Indexes = new EquatableArray<IndexModel>([.. entity.Indexes, .. added]),
        };

    /// <summary>The indexes of the entity, but those that <paramref name="removed"/> picks (063).</summary>
    public static EntityModel WithoutIndexes(
        this EntityModel entity,
        System.Func<IndexModel, bool> removed
    ) => entity with { Indexes = Without(entity.Indexes, removed) };

    /// <summary>The constraints of the entity and of its members, but those that <paramref name="removed"/> picks.</summary>
    public static EntityModel WithoutConstraints(
        this EntityModel entity,
        System.Func<ConstraintModel, PropertyModel?, bool> removed
    ) =>
        entity with
        {
            Constraints = Without(entity.Constraints, x => removed(x, null)),
            Properties = new EquatableArray<PropertyModel>([
                .. entity.Properties.Select(x => Stripped(x, removed)),
            ]),
        };

    /// <summary>
    /// What names the member in a constraint of the entity or of another member: a <c>check</c> that reads it, a
    /// <c>unique</c> or a key over it.
    /// </summary>
    public static bool Names(ConstraintModel constraint, string member) =>
        constraint.Targets.Any(x => PartName.MemberOf(x) == member)
        || constraint
            .Check?.DescendantsAndSelf()
            .OfType<NameExpression>()
            .Any(x => x.Segments[0].Text == member) == true;

    /// <summary>A <c>unique</c> of the entity or of the member that is over that member and nothing else.</summary>
    public static bool IsUniqueOverAlone(
        ConstraintModel constraint,
        PropertyModel? owner,
        string member
    ) =>
        constraint.Kind == ConstraintKind.Unique
        && (
            owner is null
                ? constraint.Targets.Count == 1
                    && PartName.MemberOf(constraint.Targets[0]) == member
                : owner.Name == member
        );

    /// <summary>The name a constraint has in the database, written or derived.</summary>
    public static string NameOf(
        this EntityModel entity,
        ConstraintModel constraint,
        PropertyModel? owner,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (constraint.SqlName is { } written)
        {
            return written;
        }

        var table = EntityTables.NameOf(entity, convention);

        if (owner is not null)
        {
            var column = EntityColumns.ValueColumn(owner, convention);

            return ConstraintNames.OfMember(constraint.Kind, table, column);
        }

        var columns = entity.ConstraintColumns(constraint.Targets, targets, convention);

        return ConstraintNames.OfEntity(constraint.Kind, table, columns);
    }

    /// <summary>Every constraint that has a name in the database, with the member it is written on.</summary>
    public static IEnumerable<(ConstraintModel Constraint, PropertyModel? Owner)> Constrained(
        this EntityModel entity
    ) =>
        entity
            .Properties.SelectMany(x =>
                x.Constraints.Select(c => (Constraint: c, Owner: (PropertyModel?)x))
            )
            .Concat(entity.Constraints.Select(c => (Constraint: c, Owner: (PropertyModel?)null)))
            .Where(x => x.Constraint.Kind != ConstraintKind.Concurrency);

    /// <summary>The member under another name, in its declaration and in every constraint that names it.</summary>
    public static EntityModel Renamed(this EntityModel entity, string from, string to) =>
        entity with
        {
            Properties = new EquatableArray<PropertyModel>([
                .. entity.Properties.Select(x =>
                    x with
                    {
                        Name = x.Name == from ? to : x.Name,
                        Constraints = Renaming(x.Constraints, from, to),
                        Kept = x.Kept?.With(y => Renaming(y, from, to)),
                    }
                ),
            ]),
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    x with
                    {
                        Name = x.Name == from ? to : x.Name,
                        KeyParts = new EquatableArray<ReferenceByPart>([
                            .. x.KeyParts.Select(part =>
                                part.SharedWith == from ? part with { SharedWith = to } : part
                            ),
                        ]),
                    }
                ),
            ]),
            Constraints = Renaming(entity.Constraints, from, to),
            Indexes = new EquatableArray<IndexModel>([
                .. entity.Indexes.Select(x => Renaming(x, from, to)),
            ]),
            Policies = new EquatableArray<PolicyModel>([
                .. entity.Policies.Select(x =>
                    x with
                    {
                        Condition = Renaming(x.Condition, from, to),
                    }
                ),
            ]),
        };

    /// <summary>
    /// The entity with a member of the target of <paramref name="reference"/> under another name, where the reference
    /// names it (040).
    /// </summary>
    public static EntityModel WithPartRenamed(
        this EntityModel entity,
        string reference,
        string from,
        string to
    ) =>
        entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    x.Name != reference
                        ? x
                        : x with
                        {
                            KeyParts = new EquatableArray<ReferenceByPart>([
                                .. x.KeyParts.Select(part =>
                                    part.Part == from ? part with { Part = to }
                                    : PartName.MemberOf(part.Part) == from
                                        ? part with
                                        {
                                            Part = PartName.WithMemberRenamed(part.Part, from, to),
                                        }
                                    : part
                                ),
                            ]),
                        }
                ),
            ]),
            // A check that is written on a member may read a part too (096).
            Properties = new EquatableArray<PropertyModel>([
                .. entity.Properties.Select(x =>
                    x with
                    {
                        Constraints = RenamingPart(x.Constraints, reference, from, to),
                        Kept = x.Kept?.With(y => RenamingPart(y, reference, from, to)),
                    }
                ),
            ]),
            Constraints = RenamingPart(entity.Constraints, reference, from, to),
            Indexes = new EquatableArray<IndexModel>([
                .. entity.Indexes.Select(x =>
                    x with
                    {
                        Members = new EquatableArray<IndexMember>([
                            .. x.Members.Select(m => m.WithPartRenamed(reference, from, to)),
                        ]),
                        Where = x.Where is null ? null : RenamingPart(x.Where, reference, from, to),
                    }
                ),
            ]),
        };

    private static EquatableArray<ConstraintModel> Renaming(
        EquatableArray<ConstraintModel> constraints,
        string from,
        string to
    ) =>
        new([
            .. constraints.Select(x =>
                x with
                {
                    Targets = new EquatableArray<string>([
                        .. x.Targets.Select(t => PartName.WithMemberRenamed(t, from, to)),
                    ]),
                    Check = x.Check is null ? null : Renaming(x.Check, from, to),
                }
            ),
        ]);

    private static IndexModel Renaming(IndexModel index, string from, string to) =>
        index with
        {
            Members = Renaming(index.Members, from, to),
            Include = Renaming(index.Include, from, to),
            Where = index.Where is null ? null : Renaming(index.Where, from, to),
        };

    private static EquatableArray<IndexMember> Renaming(
        EquatableArray<IndexMember> members,
        string from,
        string to
    ) => new([.. members.Select(x => x.WithMemberRenamed(from, to))]);

    private static Expression Renaming(Expression expression, string from, string to) =>
        expression is NameExpression name && name.Segments[0].Text == from
            ? name with
            {
                Segments = new EquatableArray<NameSegment>([
                    name.Segments[0] with
                    {
                        Text = to,
                    },
                    .. name.Segments.Skip(1),
                ]),
            }
            : expression.WithChildren(x => Renaming(x, from, to));

    private static EquatableArray<ConstraintModel> RenamingPart(
        EquatableArray<ConstraintModel> constraints,
        string reference,
        string from,
        string to
    ) =>
        new([
            .. constraints.Select(x =>
                x with
                {
                    Targets = new EquatableArray<string>([
                        .. x.Targets.Select(t => PartName.WithPartRenamed(t, reference, from, to)),
                    ]),
                    Check = x.Check is null ? null : RenamingPart(x.Check, reference, from, to),
                }
            ),
        ]);

    // Of 'reference.part' the second name alone (096).
    private static Expression RenamingPart(
        Expression expression,
        string reference,
        string from,
        string to
    ) =>
        expression is NameExpression { Segments.Count: > 1 } name
        && name.Segments[0].Text == reference
        && name.Segments[1].Text == from
            ? name with
            {
                Segments = new EquatableArray<NameSegment>([
                    name.Segments[0],
                    name.Segments[1] with
                    {
                        Text = to,
                    },
                    .. name.Segments.Skip(2),
                ]),
            }
            : expression.WithChildren(x => RenamingPart(x, reference, from, to));

    private static PropertyModel Stripped(
        PropertyModel property,
        System.Func<ConstraintModel, PropertyModel?, bool> removed
    )
    {
        var constraints = Without(property.Constraints, x => removed(x, property));

        return constraints.Count == property.Constraints.Count
            ? property
            : property with
            {
                Constraints = constraints,
                IsPrimary = constraints.Any(x => x.Kind == ConstraintKind.Primary),
                IsConcurrency = constraints.Any(x => x.Kind == ConstraintKind.Concurrency),
            };
    }

    private static EquatableArray<T> Without<T>(
        EquatableArray<T> items,
        System.Func<T, bool> removed
    )
        where T : System.IEquatable<T> => new([.. items.Where(x => !removed(x))]);

    // In the place of the one of that name, or after the others.
    private static EquatableArray<T> Replaced<T>(
        EquatableArray<T> items,
        T item,
        System.Func<T, string> name
    )
        where T : System.IEquatable<T> =>
        items.Any(x => name(x) == name(item))
            ? new([.. items.Select(x => name(x) == name(item) ? item : x)])
            : new([.. items, item]);
}
