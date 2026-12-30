using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Why a key does not take a reference (ORM036), and how to write the table instead: the members that hold the parts
/// of the reference are the key, and the reference shares them (086).
/// </summary>
internal static class ReferenceKeyRefusal
{
    /// <param name="entity">The entity whose key is refused.</param>
    /// <param name="referred">What its references may reach.</param>
    /// <param name="member">What the key names: the reference, or one part of it, under that name.</param>
    /// <param name="targets">All that the key names.</param>
    public static string Of(
        EntityModel entity,
        ReferenceTargets referred,
        PropertyModel member,
        EquatableArray<string> targets
    )
    {
        var name = PartName.MemberOf(member.Name);
        var isAlone = targets.Count == 1;
        var form = isAlone ? FormOf(entity, referred, member.Name) : null;

        if (member.IsNullable)
        {
            var optional =
                $"reference '{name}' is optional, and a key takes only required references: ";

            if (!isAlone)
            {
                return optional + "write it without '?'";
            }

            return form is null
                ? optional + "write it without '?', and along with another member"
                : optional + $"take it out of the key, {form}, and write '{name}' without '?'";
        }

        var alone = $"reference '{name}' cannot be the only member of the key of '{entity.Name}': ";

        return form is null
            ? alone + "a key takes a reference along with another member"
            : alone + $"{form}, in place of the key over '{name}'";
    }

    // Null when the target and its key do not say which members would hold the reference.
    private static string? FormOf(EntityModel entity, ReferenceTargets referred, string named)
    {
        var name = PartName.MemberOf(named);
        var reference = EntityColumns.ToOne(entity).First(x => x.Name == name);
        var target = referred.Target(reference);

        // A key made of what refers to the entity itself would be made of itself.
        if (target is null || reference.Means(entity) || !HasKeyToFollow(entity, reference, target))
        {
            return null;
        }

        // A 'by' that names no key of the target is to be corrected first.
        var problem = referred.SharedProblemOf(entity, reference, NamingConvention.Verbatim);

        if (problem is { HoldsColumns: false } or { Kind: SharedProblemKind.NoUnique })
        {
            return null;
        }

        var columns = referred.ColumnsOf(entity, reference, NamingConvention.Verbatim);
        var own = columns.Where(x => !x.IsShared).ToList();

        // One part of several that the key names alone is not the key that holds them all.
        var isOnePartOfSeveral = PartName.PartOf(named) is not null && columns.Count > 1;

        if (isOnePartOfSeveral || columns.Count == 0 || own.Any(x => x.Path.Count == 0))
        {
            return null;
        }

        return own.Count == 0
            ? OverSharedMembers(entity, columns)
            : OverNewMembers(entity, reference, columns, x => TypeOf(referred, target, x));
    }

    // Without a key that resolves, or with a 'by' that names no key, the columns are made up.
    private static bool HasKeyToFollow(
        EntityModel entity,
        ReferenceModel reference,
        EntityModel target
    )
    {
        if (reference.HasExplicitKey)
        {
            return true;
        }

        var key = EntityColumns.KeyMemberNames(target);
        var isOneReference =
            key.Count == 1 && EntityColumns.ToOne(target).Any(x => x.Name == key[0]);

        return key.Count > 0 && !isOneReference;
    }

    // Every part is held by a member already, and those are the key.
    private static string? OverSharedMembers(
        EntityModel entity,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var holders = columns.Select(x => x.Holder!).Distinct(StringComparer.Ordinal).ToList();
        var areValues = holders.All(x => entity.Properties.Any(y => y.Name == x && !y.IsNullable));

        return areValues
            ? $"write 'rules {{ primary({string.Join(", ", holders)}) }}', as it owns no column"
            : null;
    }

    // Each part that no member holds gets one, named as its column is by convention, and the reference shares it.
    private static string? OverNewMembers(
        EntityModel entity,
        ReferenceModel reference,
        IReadOnlyList<ReferenceColumn> columns,
        Func<ReferenceColumn, string> typeOf
    )
    {
        var added = columns
            .Where(x => !x.IsShared)
            .Select(x =>
                (
                    Part: string.Join(".", x.Path),
                    Member: $"{reference.Name}_{string.Join("_", x.Path)}",
                    Type: typeOf(x)
                )
            )
            .ToList();

        // A column that '@column' names is that of one member, which keeps the name.
        if (
            added.Any(x => IsTaken(entity, x.Member, x.Type))
            || (reference.NameOverride is not null && added.Count > 1)
        )
        {
            return null;
        }

        var parts = reference.HasExplicitKey
            ? reference
                .KeyParts.Select(x =>
                    x.IsShared
                        ? [x.Written]
                        : added
                            .Where(y => IsOf(y.Part, x.Part))
                            .Select(y => Shared(y.Part, y.Member))
                            .ToList()
                )
                .ToList()
            : added.Select(x => new List<string> { Shared(x.Part, x.Member) }).ToList();

        // A part that names none of the columns is one that 'by' has wrong.
        if (parts.Any(x => x.Count == 0))
        {
            return null;
        }

        var column = reference.NameOverride is { } kept ? $" @column(\"{kept}\")" : string.Empty;
        var members = string.Join(", ", added.Select(x => x.Member));

        var declarations =
            added.Count == 1
                ? $"declare '{added[0].Member}: {added[0].Type}{column} @primary'"
                : "declare "
                    + string.Join(", ", added.Select(x => $"'{x.Member}: {x.Type}'"))
                    + $" and 'rules {{ primary({members}) }}'";

        var form =
            $"{declarations} and write "
            + $"'{reference.Name}: {TargetOf(entity, reference)} "
            + $"by ({string.Join(", ", parts.SelectMany(x => x))})'";

        if (reference.NameOverride is not null)
        {
            form += $", without its '@column'";
        }

        return form + WithinSharedParts(columns, members);
    }

    // The new members alone let one row for each of their values, whatever the shared parts hold.
    private static string WithinSharedParts(IReadOnlyList<ReferenceColumn> columns, string members)
    {
        var holders = string.Join(
            ", ",
            columns.Where(x => x.IsShared).Select(x => x.Holder!).Distinct(StringComparer.Ordinal)
        );

        return holders.Length == 0
            ? string.Empty
            : $" (where '{members}' is unique only within '{holders}', "
                + $"the key is 'rules {{ primary({holders}, {members}) }}')";
    }

    private static bool IsTaken(EntityModel entity, string name, string type) =>
        EntityColumns.ToOne(entity).Any(x => x.Name == name)
        || entity.Properties.Any(x =>
            x.Name == name && !type.StartsWith(x.TypeName, StringComparison.Ordinal)
        );

    private static string TargetOf(EntityModel entity, ReferenceModel reference) =>
        reference.Alias ?? reference.TargetWrittenIn(entity.Module);

    // What a member of the owner writes after its name to have the type of the column: a scalar that has a C# type and
    // an alias say their size and column type themselves, and any other type says both.
    private static string TypeOf(
        ReferenceTargets referred,
        EntityModel target,
        ReferenceColumn column
    )
    {
        var holder = column
            .Path.Take(column.Path.Count - 1)
            .Aggregate(
                (EntityModel?)target,
                (entity, segment) =>
                    entity is not null
                    && EntityColumns.ToOne(entity).FirstOrDefault(x => x.Name == segment)
                        is { } next
                        ? referred.Target(next)
                        : null
            );

        var name = column.Path[column.Path.Count - 1];
        var member = holder?.Properties.FirstOrDefault(x => x.Name == name);

        if ((member?.Alias ?? column.CSharp?.Scalar) is { } named)
        {
            return named;
        }

        var annotation = column.ColumnType is { IsOfSize: false } columnType
            ? $" {columnType.Annotation}"
            : string.Empty;

        return $"{column.DslType}{column.Size}{annotation}";
    }

    // A part that is a reference is written column by column.
    private static bool IsOf(string column, string part) =>
        column == part || column.StartsWith(part + ".", StringComparison.Ordinal);

    private static string Shared(string part, string member) => $"{part} shared with {member}";
}
