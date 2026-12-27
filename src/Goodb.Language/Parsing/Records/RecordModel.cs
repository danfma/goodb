using System.Linq;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Records;

/// <summary>
/// A type with members and no table, key or life of its own (055): an item of a collection with a table (048), and a
/// parameter of a mutation.
/// </summary>
/// <param name="Name">The name of the <c>record</c>.</param>
/// <param name="Members">Its value members.</param>
/// <param name="Location">Where it is named.</param>
internal sealed record RecordModel(
    string Name,
    EquatableArray<PropertyModel> Members,
    LocationInfo Location
)
{
    /// <summary>
    /// The module that declares it: an entity of another module has it where it extends an abstract entity (049).
    /// </summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>The members that hold the composite key of an entity.</summary>
    public EquatableArray<ReferenceModel> References { get; init; } = new([]);

    /// <summary>
    /// Every member, in the order in which they are written in the file, those of a trait where the trait is.
    /// </summary>
    public IEnumerable<RecordMember> InOrder() =>
        Members
            .Select(x => new RecordMember(x.Name, x.NameLocation, x, Reference: null))
            .Concat(
                References.Select(x => new RecordMember(x.Name, x.NameLocation, Value: null, x))
            )
            .OrderBy(x => x.Location?.LineSpan.Start.Line)
            .ThenBy(x => x.Location?.LineSpan.Start.Character);
}

/// <summary>A member of a record: a value, or a reference that holds a key.</summary>
/// <param name="Name">The member.</param>
/// <param name="Location">Where it is named.</param>
/// <param name="Value">The value member, or null for a reference.</param>
/// <param name="Reference">The reference, or null for a value.</param>
internal sealed record RecordMember(
    string Name,
    LocationInfo? Location,
    PropertyModel? Value,
    ReferenceModel? Reference
);
