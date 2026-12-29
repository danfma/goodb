using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The type of what a member or a method is asked of.</summary>
internal abstract record ReceiverType
{
    /// <summary>One row of an entity.</summary>
    internal sealed record OfRow(CatalogEntity Entity) : ReceiverType;

    /// <summary>The rows of a collection, or of a query in parentheses.</summary>
    internal sealed record OfRows(CatalogEntity? Entity) : ReceiverType
    {
        /// <summary>The methods available on a table-backed collection (048); entity collections have no methods.</summary>
        public IReadOnlyList<MethodShape>? Methods { get; init; }

        /// <summary>The value type of the keys of a map.</summary>
        public string? Key { get; init; }

        /// <summary>The value type of the items, where they are values in the table of a collection (048).</summary>
        public string? Element { get; init; }

        /// <summary>The single value type selected by a query with <c>select</c> (087).</summary>
        public string? SelectedValue { get; init; }
    }

    /// <summary>The values that the rows of an entity hold (047), which are read as a query of them.</summary>
    internal sealed record OfReadValues(string Element, bool IsMap) : ReceiverType
    {
        /// <summary>The value type of the keys of a map.</summary>
        public string? Key { get; init; }
    }

    /// <summary>A <c>record</c> of the caller, or an item of a list of them (055).</summary>
    internal sealed record OfRecord(RecordModel Record) : ReceiverType;

    /// <summary>A value, or a collection of values.</summary>
    internal sealed record OfValue(string Type) : ReceiverType;
}
