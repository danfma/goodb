using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The type of what a member or a method is asked of.</summary>
internal abstract record ReceiverType
{
    /// <summary>One row of an entity.</summary>
    internal sealed record OfRow(CatalogEntity Entity) : ReceiverType;

    /// <summary>The rows of a collection, or of a query in parentheses.</summary>
    internal sealed record OfRows(CatalogEntity? Entity) : ReceiverType;

    /// <summary>The values that the rows of an entity hold (047), which are read as a query of them.</summary>
    internal sealed record OfReadValues(string Element, bool IsMap) : ReceiverType;

    /// <summary>A value, or a collection of values.</summary>
    internal sealed record OfValue(string Type) : ReceiverType;
}
