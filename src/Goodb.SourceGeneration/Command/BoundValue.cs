using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>The one value a <c>with</c> binding holds, and what a member needs to know to take it.</summary>
/// <param name="DslType">The GoodbQL value type.</param>
/// <param name="IsNullable">Whether the value can be null.</param>
/// <param name="KeyOf">The entity whose primary key the value is, if it is one.</param>
/// <param name="IsRowCount">Whether it is the affected-row count of an update or delete.</param>
internal sealed record BoundValue(
    string DslType,
    bool IsNullable,
    CatalogEntity? KeyOf,
    bool IsRowCount
)
{
    /// <summary>
    /// The value of a binding that runs <paramref name="command"/> on <paramref name="root"/>, or null when it
    /// returns a whole entity or a projection, which is not a value.
    /// </summary>
    public static BoundValue? Of(CommandModel command, CatalogEntity root)
    {
        if (command.Returning is { } returning)
        {
            return returning.Kind == ReturningKind.Scalar
                ? OfMember(root, returning.Members[0])
                : null;
        }

        if (command.Kind != CommandKind.Insert)
        {
            return new BoundValue("Int", IsNullable: false, KeyOf: null, IsRowCount: true);
        }

        // An insert without `returning` yields the primary key of the new row.
        return root.Model.Properties.FirstOrDefault(x => x.IsPrimary) is { } key
            ? OfMember(root, key.Name)
            : null;
    }

    /// <summary>Whether a value member can take it.</summary>
    public bool Fits(PropertyModel member) =>
        DslType == member.DslType && (!IsNullable || member.IsNullable);

    /// <summary>
    /// Whether a reference to <paramref name="target"/> can take it: the reference holds a key of that entity.
    /// </summary>
    public bool Fits(ReferenceModel reference, CatalogEntity target) =>
        !IsRowCount
        && (KeyOf is null || KeyOf == target)
        && DslType == target.Model.Properties.First(x => x.IsPrimary).DslType
        && (!IsNullable || !reference.IsRequired);

    /// <summary>The value as a diagnostic names it.</summary>
    public string Describe()
    {
        var type = IsNullable ? DslType + "?" : DslType;

        return IsRowCount ? $"an affected-row count ({type})"
            : KeyOf is not null ? $"the key of '{KeyOf.Model.Name}' ({type})"
            : type;
    }

    private static BoundValue OfMember(CatalogEntity root, string name)
    {
        var member = root.Model.Properties.First(x => x.Name == name);

        return new BoundValue(
            member.DslType,
            member.IsNullable,
            member.IsPrimary ? root : null,
            IsRowCount: false
        );
    }
}
