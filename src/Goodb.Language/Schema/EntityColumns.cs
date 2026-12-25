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
    public static bool HasIdentity(EntityModel entity) => SingleKey(entity) is not null;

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
    /// The members that make up the primary key, references included: those marked <c>@primary</c> and those of
    /// <c>@primary(…)</c>, in the order the entity names them. None without a key.
    /// </summary>
    internal static IReadOnlyList<string> KeyMemberNames(EntityModel entity) =>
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
    /// The type of the key of each entity that has one, which types the columns that refer to it. Of an entity declared
    /// again, the first counts.
    /// </summary>
    internal static Dictionary<string, string> KeyTypes(IEnumerable<EntityModel> entities)
    {
        var types = new Dictionary<string, string>(System.StringComparer.Ordinal);

        foreach (var entity in entities)
        {
            if (
                !types.ContainsKey(entity.Name)
                && (SingleKey(entity) ?? entity.Properties.FirstOrDefault(x => x.IsPrimary))
                    is { } key
            )
            {
                types[entity.Name] = key.DslType;
            }
        }

        return types;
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

    /// <summary>The C# property name for a to-one reference's foreign-key scalar (e.g. <c>WriterId</c>).</summary>
    internal static string ForeignKeyProperty(ReferenceModel reference) =>
        Naming.ToPascalCase(reference.Name) + "Id";

    /// <summary>The CLR type of a to-one reference's foreign-key scalar (the target entity's PK CLR type).</summary>
    internal static string ForeignKeyClrType(
        ReferenceModel reference,
        IReadOnlyDictionary<string, string> refPkDslTypes
    )
    {
        var dsl = ForeignKeyDslType(reference, refPkDslTypes);
        return TypeMap.TryMap(dsl, out var clr) ? clr : "global::System.Guid";
    }

    /// <summary>The GoodbQL type of a to-one reference's foreign key (the target entity's PK type).</summary>
    internal static string ForeignKeyDslType(
        ReferenceModel reference,
        IReadOnlyDictionary<string, string> refPkDslTypes
    ) => refPkDslTypes.TryGetValue(reference.TargetEntity, out var type) ? type : "Uuid";

    /// <summary>
    /// What a constraint of the entity may name in <c>@primary(…)</c>, <c>@unique(…)</c> and <c>@check(…)</c>: its value members and its
    /// to-one references, each of these standing for its column and typed as the key it refers to (027).
    /// </summary>
    internal static List<PropertyModel> ConstraintMembers(
        EntityModel entity,
        IReadOnlyDictionary<string, string> refPkDslTypes,
        NamingConvention convention
    )
    {
        var references = ToOne(entity)
            .Select(x => new PropertyModel(
                x.Name,
                ForeignKeyDslType(x, refPkDslTypes),
                ForeignKeyClrType(x, refPkDslTypes),
                IsNullable: !x.IsRequired,
                IsPrimary: false,
                IsConcurrency: false,
                NameOverride: ForeignKeyColumn(x, convention)
            ));

        return [.. entity.Properties, .. references];
    }

    /// <summary>
    /// What the columns of an entity hold, in the order a read selects them and its materializer reads them: the value
    /// members as declared, then the to-one references.
    /// </summary>
    internal static List<T> InSelectOrder<T>(
        EntityModel entity,
        Func<PropertyModel, T> value,
        Func<ReferenceModel, T> reference
    ) => [.. entity.Properties.Select(value), .. ToOne(entity).Select(reference)];

    /// <summary>Value-column database names (declaration order) followed by the to-one FK columns.</summary>
    internal static List<string> SelectColumnNames(
        EntityModel entity,
        NamingConvention convention
    ) =>
        InSelectOrder(
            entity,
            x => ValueColumn(x, convention),
            x => ForeignKeyColumn(x, convention)
        );
}
