using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>The one value a <c>with</c> binding holds, and what a member needs to know to take it.</summary>
/// <param name="DslType">The GoodbQL value type (or entity name when holding a primary key).</param>
/// <param name="TypeName">The type as a message names it: the alias the member was declared with, if any.</param>
/// <param name="IsNullable">Whether the value can be null.</param>
/// <param name="KeyOf">The entity whose primary key (<c>&lt;Entity&gt;Key</c>) the value is, if it is one (086).</param>
/// <param name="IsRowCount">Whether it is the affected-row count of an update or delete.</param>
internal sealed record BoundValue(
    string DslType,
    string TypeName,
    bool IsNullable,
    CatalogEntity? KeyOf,
    bool IsRowCount
)
{
    /// <summary>The alias of the row of the command that is bound.</summary>
    public string Alias { get; init; } = string.Empty;

    /// <summary>The C# type of the user that the value has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The scalar that it is declared with, with a C# type or without, or null (092).</summary>
    public string? Scalar { get; init; }

    /// <summary>The type as the user declared it, where a message tells a value from a key (#240).</summary>
    public string DeclaredType => TypeName == DslType ? Scalar ?? TypeName : TypeName;

    /// <summary>
    /// The value of a binding that runs <paramref name="command"/> on <paramref name="root"/>, or null when it
    /// returns a list, a whole entity or a projection, which is not a value.
    /// </summary>
    public static BoundValue? Of(
        CommandModel command,
        CatalogEntity root,
        string module,
        EntityCatalog entities,
        NamingConvention convention
    )
    {
        if (command.Returning is { } returning)
        {
            return command.ReturnsRowList || returning.Kind != ReturningKind.Scalar ? null
                : ReturnedMembers.Of(command, root, module, entities, convention) is { } members
                    ? OfReference(members)
                : OfMember(
                    root,
                    FilterPresence
                        .AfterTheWrite(command, root, entities, convention)
                        .Marked(returning)
                        .Members[0]
                );
        }

        if (command.Kind != CommandKind.Insert || command.Conflict is { IsFromUpdate: true })
        {
            return new BoundValue("Int", "Int", IsNullable: false, KeyOf: null, IsRowCount: true);
        }

        // An insert without `returning` yields the primary key (`<Entity>Key`) of the new row (086).
        if (EntityColumns.HasIdentity(root.Model))
        {
            var name = root.Model.Name;

            return new BoundValue(name, name, IsNullable: false, KeyOf: root, IsRowCount: false);
        }

        return null;
    }

    /// <summary>Whether a plain value member (or own scalar reference part) can take it.</summary>
    public bool Fits(PropertyModel member) =>
        KeyOf is null && DslType == member.DslType && (!IsNullable || member.IsNullable);

    /// <summary>Whether an own scalar column of a reference part assignment can take it (086).</summary>
    public bool FitsColumn(ReferenceColumn column, bool isOptionalReference) =>
        KeyOf is null && DslType == column.DslType && (!IsNullable || isOptionalReference);

    /// <summary>
    /// Whether a reference whose resolved key type is <paramref name="keyType"/> on <paramref name="target"/> can take
    /// it: an <c>insert</c> binding holds the target's primary key (<c>&lt;Entity&gt;Key</c>) (086).
    /// </summary>
    public bool Fits(ReferenceModel reference, CatalogEntity target, EntityKeyType keyType) =>
        !IsRowCount
        && KeyOf == target
        && keyType.IsPrimary
        && (!IsNullable || !reference.IsRequired);

    /// <summary>The value as a diagnostic names it.</summary>
    public string Describe()
    {
        var type = IsNullable ? TypeName + "?" : TypeName;

        return IsRowCount ? $"an affected-row count ({type})"
            : KeyOf is not null
                ? $"the primary key of '{KeyOf.Model.Name}' ('{EntityKeyProperties.TypeName(KeyOf.Model.Name)}{(IsNullable ? "?" : string.Empty)}')"
            : type;
    }

    // The key of a reference is taken as that of a new row is, which is the primary key. One that the row refers by instead
    // has no member to go to but a reference by the same members, and is none here; each of its parts is a value.
    private static BoundValue? OfReference(ReturnedMembers members)
    {
        if (members.Alone() is not { } value)
        {
            return null;
        }

        if (value.Key is { } key)
        {
            var name = key.Entity.Model.Name;

            return key.KeyType.IsPrimary
                ? new BoundValue(name, name, value.CanBeNull, KeyOf: key.Entity, IsRowCount: false)
                : null;
        }

        return new BoundValue(
            value.Type.Name,
            value.TypeName,
            value.CanBeNull,
            KeyOf: null,
            IsRowCount: false
        )
        {
            CSharp = value.CSharp,
            Scalar = value.ScalarName,
        };
    }

    private static BoundValue OfMember(CatalogEntity root, SelectedMember returned)
    {
        var member = root.Model.Properties.First(x => x.Name == returned.Name);

        return new BoundValue(
            member.DslType,
            member.TypeName,
            member.IsNullable && !returned.IsPresent,
            KeyOf: null,
            IsRowCount: false
        )
        {
            CSharp = member.CSharp,
            Scalar = member.Scalar,
        };
    }
}
