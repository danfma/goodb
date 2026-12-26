using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Where the values of a collection of values are kept. What reads or writes a collection asks this, so that another
/// place to keep them is one more of these.
/// </summary>
internal abstract record ValueStorage
{
    /// <summary>Whether a statement may write the collection through its owner.</summary>
    public abstract bool AcceptsWrites { get; }

    /// <summary>Whether the values are rows that a query reads, and not a value of the owner's own row.</summary>
    public abstract bool IsReadByRows { get; }
}

/// <summary>One column of the table of the owner (037).</summary>
internal sealed record OwnerColumnStorage : ValueStorage
{
    public static readonly OwnerColumnStorage Instance = new();

    private OwnerColumnStorage() { }

    public override bool AcceptsWrites => true;

    public override bool IsReadByRows => false;
}

/// <summary>
/// A member of each row of an entity that refers to the owner (047), as <c>(from: Contact, value: address)</c> says.
/// The entity is the target of the reference that has this.
/// </summary>
/// <param name="ElementType">The DSL type of the values, a custom scalar as its base.</param>
/// <param name="Member">The member of the element that <c>value:</c> names.</param>
/// <param name="Location">Where <c>value:</c> is written.</param>
internal sealed record EntityMemberStorage(string ElementType, string Member, LocationInfo Location)
    : ValueStorage
{
    public override bool AcceptsWrites => false;

    public override bool IsReadByRows => true;
}

internal static class ValueStorages
{
    /// <summary>Where the values of a member are kept, or null for one that is no collection of values.</summary>
    public static ValueStorage? StorageOf(this EntityModel entity, string member) =>
        entity.Properties.Any(x => x.Name == member && x.IsValueCollection)
            ? OwnerColumnStorage.Instance
            : entity.References.FirstOrDefault(x => x.Name == member)?.Storage;
}
