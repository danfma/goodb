using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Completions;

/// <summary>The type of what a member or a method is asked of.</summary>
internal abstract record ReceiverType
{
    /// <summary>One row of an entity, optionally reached through a specific reference on its owner (086, 087).</summary>
    internal sealed record OfRow(
        CatalogEntity Entity,
        ReferenceModel? Via = null,
        CatalogEntity? Owner = null
    ) : ReceiverType;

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

    /// <summary>One named member of a group's keys or of <c>group { … }</c> (087).</summary>
    internal sealed record NamedMember(string Name, ReceiverType? Type, bool IsNullable = false);

    /// <summary>One leaf column path and GoodbQL value type inside an entity key held by a group (086, 087).</summary>
    internal sealed record KeyPart(IReadOnlyList<string> Path, string DslType);

    /// <summary>
    /// The typed key of an entity held as a group key (086, 087): only the paths of the referenced key can be read.
    /// </summary>
    internal sealed record OfKey(CatalogEntity Entity, IReadOnlyList<KeyPart> Parts) : ReceiverType;

    /// <summary>The group introduced by <c>group … by … into g</c>: its members are its keys and its elements are its rows (087).</summary>
    internal sealed record OfGroup(IReadOnlyList<NamedMember> Keys, ReceiverType? Element)
        : ReceiverType;

    /// <summary>The row shape inside <c>from x in g</c> when <c>g</c> came from <c>group { … }</c> (087).</summary>
    internal sealed record OfGroupShape(IReadOnlyList<NamedMember> Fields) : ReceiverType;

    /// <summary>A <c>record</c> of the caller, or an item of a list of them (055).</summary>
    internal sealed record OfRecord(RecordModel Record) : ReceiverType;

    /// <summary>A value, or a collection of values.</summary>
    internal sealed record OfValue(string Type) : ReceiverType
    {
        /// <summary>The scalar that it is declared or cast with (092), or null where none is known.</summary>
        public string? Scalar { get; init; }
    }
}
