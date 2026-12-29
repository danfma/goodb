using System.Collections.Generic;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Command;

/// <summary>What a statement over the table of a collection (048) binds at one of its parameters.</summary>
internal abstract record CollectionBind;

/// <summary>One part of the key of the owner that the statements are run for.</summary>
/// <param name="Part">Its place in the key.</param>
internal sealed record OwnerKeyBind(int Part) : CollectionBind;

/// <summary>Which list of the items of a collection is bound.</summary>
internal enum ItemList
{
    /// <summary>The values of a <c>Set</c> or a <c>List</c>.</summary>
    Values,

    /// <summary>The keys of a <c>Map</c>.</summary>
    Keys,

    /// <summary>The values of a <c>Map</c>, in the order of its keys.</summary>
    MapValues,

    /// <summary>The one value or key that is given, as a list of it.</summary>
    One,
}

/// <summary>One list of the items that a command gives.</summary>
/// <param name="Source">The parameter, literal or binding that gives them.</param>
/// <param name="List">Which list of it.</param>
/// <param name="Type">The type of the items.</param>
internal sealed record ItemsBind(SqlInput Source, ItemList List, GoodbType Type) : CollectionBind
{
    /// <summary>The property of each item that is bound, where the items are of a <c>record</c>.</summary>
    public string? Member { get; init; }

    /// <summary>Whether the property may have no value.</summary>
    public bool IsNullable { get; init; }

    /// <summary>The C# type of the user that the property has (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The digits after the point that the column which keeps them holds (079), or null for no limit.</summary>
    public DecimalLimit? Limit { get; init; }
}

/// <summary>How many items a parameter holds.</summary>
/// <param name="Parameter">The parameter.</param>
internal sealed record CountBind(ParameterInput Parameter) : CollectionBind;

/// <summary>A statement over the table of a collection, run for one owner.</summary>
/// <param name="Statement">The statement.</param>
/// <param name="Binds">What it binds, in the order of its parameters.</param>
internal sealed record CollectionStatement(
    SqlStatement Statement,
    IReadOnlyList<CollectionBind> Binds
);

/// <summary>What a command does to one collection with a table, as statements that run for each owner.</summary>
/// <param name="Member">The member.</param>
/// <param name="Statements">The statements, in the order they run.</param>
internal sealed record CollectionWrite(
    string Member,
    IReadOnlyList<CollectionStatement> Statements
);
