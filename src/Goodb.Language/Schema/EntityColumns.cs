using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Single source of truth for an entity's flat column layout (009 P-A): value columns in declaration
/// order, followed by the foreign-key column of each single (to-one) reference, <c>&lt;ref&gt;_id</c> unless
/// annotated, in reference declaration order. Every place that SELECTs / RETURNs a full entity (the binding's
/// <c>SelectByKey</c>, a full-entity query <c>select a</c>, an insert/update <c>returning</c> entity)
/// and the entity's materializer ctor MUST agree on this ordering, or positional reads misalign.
/// To-many collections (Set/List/Bag/Map) are schema metadata only — they contribute no column.
/// </summary>
internal static class EntityColumns
{
    /// <summary>Whether the class is equal by its key, so that it declares <c>Equals</c> and <c>GetHashCode</c>.</summary>
    public static bool HasIdentity(EntityModel entity) =>
        SingleKey(entity) is not null || HasCompositeKey(entity);

    /// <summary>Whether the primary key is of several members, which have a column each or more.</summary>
    public static bool HasCompositeKey(EntityModel entity) => KeyNames(entity).Count > 1;

    /// <summary>The single (to-one) references, in declaration order — each backs a column.</summary>
    internal static IEnumerable<ReferenceModel> ToOne(EntityModel entity) =>
        entity.References.Where(r => r.Kind == ReferenceKind.Ref);

    /// <summary>
    /// The one member whose column is the whole primary key: marked <c>primary</c> itself, or the only target of the
    /// entity's <c>@primary(…)</c>. <see langword="null"/> without a key, or when the key spans several columns.
    /// </summary>
    internal static PropertyModel? SingleKey(EntityModel entity)
    {
        var members = entity.Properties.Where(x => x.IsPrimary).ToList();
        var declared = entity.Constraints.Where(x => x.Kind == ConstraintKind.Primary).ToList();

        if (declared.Count == 0)
        {
            return members.Count == 1 ? members[0] : null;
        }

        return members.Count == 0 && declared.Count == 1 && declared[0].Targets.Count == 1
            ? entity.Properties.FirstOrDefault(x => x.Name == declared[0].Targets[0])
            : null;
    }

    /// <summary>
    /// The members that make up the primary key, references included: those that <see cref="KeyNames"/> name, whole or
    /// by a part.
    /// </summary>
    internal static IReadOnlyList<string> KeyMemberNames(EntityModel entity) =>
        KeyNames(entity).Select(PartName.MemberOf).Distinct().ToList();

    /// <summary>
    /// What the primary key names: the members marked <c>@primary</c> and those of <c>@primary(…)</c>, which may be a
    /// <see cref="PartName"/>, in the order the entity names them. None without a key.
    /// </summary>
    internal static IReadOnlyList<string> KeyNames(EntityModel entity) =>
        entity
            .Properties.Where(x => x.IsPrimary)
            .Select(x => x.Name)
            .Concat(
                entity
                    .Constraints.Where(x => x.Kind == ConstraintKind.Primary)
                    .SelectMany(x => x.Targets)
            )
            .Distinct()
            .ToList();

    /// <summary>
    /// Whether a name of a key is that of the member: its own, a part of a reference that shares it, or a whole
    /// reference that shares it (040), directly or through another reference.
    /// </summary>
    internal static bool IsNamedBy(
        EntityModel entity,
        string member,
        string name,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf
    )
    {
        if (name == member)
        {
            return true;
        }

        var reference = ToOne(entity).FirstOrDefault(x => x.Name == PartName.MemberOf(name));

        if (reference is null)
        {
            return false;
        }

        if (PartName.PartOf(name) is { } part)
        {
            return reference.SharedParts.Any(y => y.Part == part && y.SharedWith == member)
                || PartName.Named(name, columnsOf(reference)).Any(x => x.Holder == member);
        }

        return reference.SharedParts.Any(y => y.SharedWith == member)
            || columnsOf(reference).Any(x => x.Holder == member);
    }

    /// <summary>
    /// The column of a value member: the one <c>@column("…")</c> names, as written, or else its name under
    /// the convention.
    /// </summary>
    internal static string ValueColumn(PropertyModel member, NamingConvention convention) =>
        NamingConventions.Resolve(member.Name, member.NameOverride, convention);

    /// <summary>
    /// The column of a to-one reference: the one <c>@column("…")</c> names, as written, or else
    /// <c>&lt;ref&gt;_id</c>.
    /// </summary>
    internal static string ForeignKeyColumn(
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        NamingConventions.Resolve(
            reference.Name,
            reference.NameOverride,
            convention,
            suffix: "_id"
        );

    /// <summary>
    /// What a constraint of the entity may name in <c>@primary(…)</c>, <c>@unique(…)</c> and <c>@check(…)</c>: its value
    /// members and its to-one references, each of these standing for its column and typed as the key it refers to
    /// (027). One of several columns (040) is typed as the entity it refers to, which no expression takes. Each part of a
    /// reference is there under its <see cref="PartName"/>, typed as that part.
    /// </summary>
    internal static List<PropertyModel> ConstraintMembers(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    ) => ConstraintMembers(entity, x => targets.ColumnsOf(entity, x, convention));

    /// <summary>The same, for who says the columns of a reference in another way.</summary>
    internal static List<PropertyModel> ConstraintMembers(
        EntityModel entity,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf
    )
    {
        var references = ToOne(entity)
            .Select(x => (Reference: x, Columns: columnsOf(x)))
            .Where(x => x.Columns.Count > 0)
            .ToList();

        return
        [
            .. entity.Properties,
            .. references.Select(x => StandingFor(x.Reference, x.Reference.Name, x.Columns)),
            .. references.SelectMany(x => PartsOf(x.Reference, x.Columns)),
        ];
    }

    private static IEnumerable<PropertyModel> PartsOf(
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        PartName
            .AllOf(reference.Name, columns)
            .Select(name =>
            {
                var named = PartName.Named(name, columns).ToList();

                return StandingFor(reference, name, named) with
                {
                    HeldPart = new HeldReferencePart(
                        named[0].IsShared,
                        reference.IsRequired ? new([]) : GuardsOf(named[0], columns)
                    ),
                };
            });

    // As a query reads it: a column of the reference itself is null without it, and that of a member of the owner may
    // not be, unless it is the one that says so.
    private static EquatableArray<string> GuardsOf(
        ReferenceColumn column,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var guards = columns.GuardColumns().Select(x => x.Column).ToList();

        return !column.IsShared || (guards.Count == 1 && guards[0] == column.Column)
            ? new([])
            : new([.. guards]);
    }

    private static PropertyModel StandingFor(
        ReferenceModel reference,
        string name,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var type = columns.Count > 1 ? reference.TargetEntity : columns[0].DslType;

        return new PropertyModel(
            name,
            type,
            TypeMap.TryMap(type, out var clr) ? clr : type,
            IsNullable: !reference.IsRequired,
            IsPrimary: false,
            IsConcurrency: false,
            NameOverride: columns[0].Column
        )
        {
            ColumnType = columns[0].ColumnType,
            StandsForReference = true,
        };
    }

    /// <summary>
    /// Where a row keeps each of the <see cref="ConstraintMembers(EntityModel, ReferenceTargets, NamingConvention)"/>: the column of a value member, or those of a to-one
    /// reference, the shared ones included; and each <see cref="PartName"/> of a reference.
    /// </summary>
    internal static Dictionary<string, IReadOnlyList<string>> ColumnsByMember(
        EntityModel entity,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        NamingConvention convention
    )
    {
        var values = entity.Properties.Select(x =>
            (x.Name, Columns: (IReadOnlyList<string>)[ValueColumn(x, convention)])
        );

        var references = ToOne(entity).SelectMany(x => ColumnsByName(x.Name, columnsOf(x)));

        return values
            .Concat(references)
            .GroupBy(x => x.Name)
            .ToDictionary(x => x.Key, x => x.Last().Columns);
    }

    /// <summary>The columns of the entity that may be null: of its optional members and references.</summary>
    internal static HashSet<string> NullableColumns(
        EntityModel entity,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        NamingConvention convention
    ) =>
        new(
            entity
                .Properties.Where(x => x.IsNullable)
                .Select(x => ValueColumn(x, convention))
                .Concat(
                    ToOne(entity)
                        .Where(x => !x.IsRequired)
                        .SelectMany(x => columnsOf(x).NullableColumns())
                        .Select(x => x.Column)
                ),
            StringComparer.Ordinal
        );

    // The reference under its own name, and under that of each of its parts.
    private static IEnumerable<(string Name, IReadOnlyList<string> Columns)> ColumnsByName(
        string reference,
        IReadOnlyList<ReferenceColumn> columns
    ) =>
        PartName
            .AllOf(reference, columns)
            .Prepend(reference)
            .Select(name =>
                (
                    name,
                    (IReadOnlyList<string>)[.. PartName.Named(name, columns).Select(x => x.Column)]
                )
            );

    /// <summary>
    /// Whether a member of <see cref="ConstraintMembers(EntityModel, ReferenceTargets, NamingConvention)"/> is a reference of several columns, which is no one value: its
    /// type is the entity that it refers to.
    /// </summary>
    internal static bool IsSeveralColumns(PropertyModel member) =>
        !member.IsValueCollection && !TypeMap.TryMap(member.DslType, out _);

    /// <summary>
    /// What the columns of an entity hold, in the order a read selects them and its materializer reads them: the value
    /// members as declared, then the columns of the to-one references.
    /// </summary>
    internal static List<T> InSelectOrder<T>(
        EntityModel entity,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        Func<PropertyModel, T> value,
        Func<ReferenceModel, ReferenceColumn, T> reference
    ) =>
        [
            .. entity.Properties.Select(value),
            .. ToOne(entity)
                .SelectMany(x => columnsOf(x).Own().Select(column => reference(x, column))),
        ];

    /// <summary>Value-column database names (declaration order) followed by the to-one FK columns.</summary>
    internal static List<string> SelectColumnNames(
        EntityModel entity,
        Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> columnsOf,
        NamingConvention convention
    ) => InSelectOrder(entity, columnsOf, x => ValueColumn(x, convention), (_, x) => x.Column);
}
