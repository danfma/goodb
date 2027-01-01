using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>What a shaped query selects, and how each row becomes its nested records.</summary>
/// <param name="Items">The select list.</param>
/// <param name="Joins">The joins the select list needs.</param>
/// <param name="Result">What a row becomes.</param>
/// <param name="Records">The records to declare, an outer one before those it nests.</param>
/// <param name="Declarations">What the result is read with: the readers of its collections and their comparers.</param>
internal sealed record ShapePlan(
    IReadOnlyList<SqlSelectItem> Items,
    IReadOnlyList<SqlJoin> Joins,
    ResultValue Result,
    IReadOnlyList<RecordPlan> Records,
    IReadOnlyList<CollectionDeclaration> Declarations
)
{
    /// <summary>Where the queries in parentheses that a member of the result was planned from are.</summary>
    public IReadOnlyCollection<LocationInfo> PlannedQueries { get; init; } = [];

    /// <summary>The type of a single-value result (042, 056), or null when the result is a record.</summary>
    public ResultType? ValueType { get; init; }
}

/// <summary>The type of a member of a result.</summary>
/// <param name="IsNullable">Whether it may hold no value.</param>
internal abstract record ResultType(bool IsNullable)
{
    public abstract string ClrName { get; }
}

/// <summary>A type by its name: that of a value, or of a record of the result.</summary>
internal sealed record NamedResultType(string Name, bool IsNullable = false)
    : ResultType(IsNullable)
{
    public override string ClrName => IsNullable ? Name + "?" : Name;
}

/// <summary>The elements of a collection, in their order.</summary>
internal sealed record ListResultType(ResultType Element) : ResultType(false)
{
    public override string ClrName =>
        $"global::System.Collections.Generic.IReadOnlyList<{Element.ClrName}>";
}

/// <summary>The only element of a collection, or null without one (114).</summary>
internal sealed record SingleResultType(ResultType Element) : ResultType(true)
{
    public override string ClrName => Element.ClrName + "?";
}

/// <summary>The elements of a <c>Set</c>.</summary>
internal sealed record SetResultType(ResultType Element) : ResultType(false)
{
    public override string ClrName =>
        $"global::System.Collections.Generic.IReadOnlySet<{Element.ClrName}>";
}

/// <summary>The elements of a <c>Map</c>, by their keys.</summary>
/// <param name="Key">The type of a key.</param>
/// <param name="Element">The type of an element.</param>
internal sealed record MapResultType(string Key, ResultType Element) : ResultType(false)
{
    public override string ClrName =>
        $"global::System.Collections.Generic.IReadOnlyDictionary<{Key}, {Element.ClrName}>";
}

/// <summary>A record to declare.</summary>
internal sealed record RecordPlan(string Name, IReadOnlyList<RecordMember> Members);

/// <summary>A member of a record, by the name the schema or the query gives it.</summary>
internal sealed record RecordMember(string Name, ResultType Type);

/// <summary>How a value of a result is made.</summary>
internal abstract record ResultValue;

/// <summary>A column of the row.</summary>
/// <param name="Ordinal">Its place in the row.</param>
/// <param name="Type">The type of its values.</param>
/// <param name="ClrType">The type it is read as.</param>
/// <param name="CanBeNull">Whether a NULL is no value.</param>
internal sealed record RowRead(int Ordinal, GoodbType Type, string ClrType, bool CanBeNull)
    : ResultValue
{
    /// <summary>The C# type of the user that what is read becomes (045), or null.</summary>
    public CSharpType? CSharp { get; init; }
}

/// <summary>Whether a column of the row is NULL, which says that what it is the key of is absent.</summary>
internal sealed record RowIsNull(int Ordinal) : ResultValue;

/// <summary>A column of a collection, at the current element.</summary>
/// <param name="Column">Its place among the columns of the collection.</param>
/// <param name="Type">The type of its values.</param>
/// <param name="ClrType">The type of one value.</param>
/// <param name="Presence">When it can be NULL.</param>
internal sealed record ElementRead(
    int Column,
    GoodbType Type,
    string ClrType,
    ColumnPresence Presence
) : ResultValue
{
    /// <summary>The C# type of the user that what is read becomes (045), or null.</summary>
    public CSharpType? CSharp { get; init; }
}

/// <summary>Whether a column of a collection is NULL at the current element.</summary>
internal sealed record ElementIsNull(int Column) : ResultValue;

/// <summary>A collection of the row, read by the reader of the record named.</summary>
/// <param name="Ordinal">Where its columns start in the row.</param>
/// <param name="Reader">The record that the reader is of.</param>
internal sealed record CollectionValue(int Ordinal, string Reader) : ResultValue;

/// <summary>A record made of values.</summary>
/// <param name="Type">Its name.</param>
/// <param name="IsUserType">Whether it is the type of <c>into</c>, which the user declares.</param>
/// <param name="Arguments">Its values.</param>
internal sealed record Construction(
    string Type,
    bool IsUserType,
    IReadOnlyList<ConstructionArgument> Arguments
) : ResultValue
{
    /// <summary>The key that it is, where it is the one that a reference holds (086); null for a record.</summary>
    public SelectedKey? Key { get; init; }
}

/// <summary>What key a selected reference holds.</summary>
/// <param name="Entity">The entity that the reference leads to.</param>
/// <param name="Type">Which of its keys it is.</param>
internal sealed record SelectedKey(CatalogEntity Entity, EntityKeyType Type);

/// <summary>
/// An entity made of its members, as one item of a map is read whole (047), at a place in the row that its own reader
/// does not start at.
/// </summary>
/// <param name="Type">The class of the entity.</param>
/// <param name="Members">Its values, under the names of its properties.</param>
internal sealed record EntityConstruction(string Type, IReadOnlyList<ConstructionArgument> Members)
    : ResultValue;

/// <summary>A value of a record, under the name of its member where the order of the members is not known.</summary>
internal sealed record ConstructionArgument(string? Member, ResultValue Value);

/// <summary>A value that is there only when what owns it is.</summary>
/// <param name="IsAbsent">Predicate yielding <see langword="true"/> when the value is absent.</param>
/// <param name="Value">The value constructed when present.</param>
/// <param name="NullableType">
/// Non-null CLR type name when <paramref name="Value"/> is a value type (struct) requiring <c>(T?)null</c> (086).
/// </param>
internal sealed record PresentValue(
    ResultValue IsAbsent,
    ResultValue Value,
    string? NullableType = null
) : ResultValue;

/// <summary>Something a result is read with, declared beside the query.</summary>
internal abstract record CollectionDeclaration;

/// <summary>What a column of a collection is read as.</summary>
/// <param name="ClrType">The type of one value.</param>
/// <param name="IsNullable">Whether it can be NULL.</param>
internal readonly record struct ColumnType(string ClrType, bool IsNullable)
{
    /// <summary>
    /// The collection of values (037) that each element of the column holds, which then says how it is read instead of
    /// the other two; null for a column of values.
    /// </summary>
    public GoodbType? Collection { get; init; }
}

/// <summary>Reads the collection of a result from its columns.</summary>
/// <param name="Record">The record it is named after.</param>
/// <param name="Type">What it returns.</param>
/// <param name="Element">The type of an element.</param>
/// <param name="Value">What an element is made of.</param>
/// <param name="Columns">The type each column is read as.</param>
internal sealed record CollectionReaderPlan(
    string Record,
    ResultType Type,
    ResultType Element,
    ResultValue Value,
    IReadOnlyList<ColumnType> Columns
) : CollectionDeclaration
{
    /// <summary>The key of an element of a <c>Map</c>.</summary>
    public ResultValue? Key { get; init; }

    /// <summary>
    /// What compares the elements of a <c>Set</c> by their key; null where they compare as their type does.
    /// </summary>
    public KeyComparerPlan? Comparer { get; init; }
}

/// <summary>Compares the elements of a <c>Set</c> by their key.</summary>
/// <param name="Record">The record it is named after.</param>
/// <param name="Key">Where an element holds its key.</param>
internal sealed record KeyComparerPlan(string Record, IReadOnlyList<ElementKeyPath> Key)
    : CollectionDeclaration
{
    /// <summary>The type of an element where it is that of <c>into</c> (046); null where it is the record.</summary>
    public string? UserType { get; init; }
}
