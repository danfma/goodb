using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What a collection of values that an entity holds reads (047), as <c>(from: Contact, value: address)</c> says: the
/// member of each element that is a value of the collection.
/// </summary>
/// <param name="ElementType">The DSL type of the values, a custom scalar as its base.</param>
/// <param name="Member">The member of the element that <c>value:</c> names.</param>
/// <param name="Location">Where <c>value:</c> is written.</param>
internal sealed record CollectionValues(string ElementType, string Member, LocationInfo Location);
