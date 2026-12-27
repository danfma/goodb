using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Query;

/// <summary>When a selected column can be NULL.</summary>
internal enum ColumnPresence
{
    /// <summary>Never.</summary>
    Always,

    /// <summary>When the member itself is null.</summary>
    Optional,

    /// <summary>Only when the reference that owns it is absent, in which case it is not read.</summary>
    WithItsOwner,
}

/// <summary>
/// The columns a shape selects, each paired with how it is read: from the current row, or from the current element of a
/// collection.
/// </summary>
internal interface IShapeColumns
{
    /// <summary>Selects a column and returns how it is read.</summary>
    ResultValue Read(ColumnExpr column, PropertyModel member, ColumnPresence presence);

    /// <summary>Selects a value and returns how it is read.</summary>
    ResultValue ReadValue(
        SqlExpr value,
        GoodbType type,
        string clrType,
        ColumnPresence presence,
        CSharpType? converted = null
    );

    /// <summary>Selects a reference's key and returns what tells whether the reference is absent.</summary>
    ResultValue IsAbsent(SqlExpr key, GoodbType type, string clrType);

    /// <summary>Selects a collection and returns it as read by the reader of <paramref name="record"/>.</summary>
    ResultValue ReadCollection(CollectionItem collection, string record);
}

/// <summary>Columns read from the row by ordinal.</summary>
internal sealed class RowColumns : IShapeColumns
{
    private readonly List<SqlSelectItem> _items = [];
    private int _nextOrdinal;

    public IReadOnlyList<SqlSelectItem> Items => _items;

    public ResultValue Read(ColumnExpr column, PropertyModel member, ColumnPresence presence)
    {
        var type = GoodbType.From(member.DslType);
        var ordinal = Select(new ExpressionItem(column) { ValueType = type }, width: 1);

        return new RowRead(ordinal, type, ReadAs(member), presence == ColumnPresence.Optional)
        {
            CSharp = member.CSharp,
        };
    }

    public ResultValue ReadValue(
        SqlExpr value,
        GoodbType type,
        string clrType,
        ColumnPresence presence,
        CSharpType? converted = null
    )
    {
        var ordinal = Select(new ExpressionItem(value) { ValueType = type }, width: 1);

        return new RowRead(ordinal, type, clrType, presence == ColumnPresence.Optional)
        {
            CSharp = converted,
        };
    }

    // The C# type that the column of a member is read as, which a type of the user is converted from.
    public static string ReadAs(PropertyModel member) =>
        member.CSharp?.DatabaseTypeName ?? member.ClrType;

    public ResultValue IsAbsent(SqlExpr key, GoodbType type, string clrType) =>
        new RowIsNull(Select(new ExpressionItem(key) { ValueType = type }, width: 1));

    public ResultValue ReadCollection(CollectionItem collection, string record) =>
        new CollectionValue(Select(collection, collection.Columns.Count), record);

    private int Select(SqlSelectItem item, int width)
    {
        var ordinal = _nextOrdinal;
        _items.Add(item);
        _nextOrdinal += width;

        return ordinal;
    }
}

/// <summary>Columns of a collection: each is read whole, then indexed by element.</summary>
internal sealed class ElementColumns : IShapeColumns
{
    private readonly List<SqlExpr> _expressions = [];
    private readonly List<GoodbType?> _types = [];
    private readonly List<ColumnType> _readAs = [];

    /// <summary>The type each column is read as, in the order they were selected.</summary>
    public IReadOnlyList<ColumnType> Types => _readAs;

    public ResultValue Read(ColumnExpr column, PropertyModel member, ColumnPresence presence)
    {
        var clrType = RowColumns.ReadAs(member);
        var type = GoodbType.From(member.DslType);
        var readAs = new ColumnType(clrType, presence != ColumnPresence.Always);

        return new ElementRead(Select(column, readAs, type), type, clrType, presence)
        {
            CSharp = member.CSharp,
        };
    }

    /// <summary>The key of a map, which is selected once though the element may show the member too.</summary>
    public ResultValue ReadKey(ColumnExpr column, PropertyModel member)
    {
        var selected = _expressions.IndexOf(column);
        var type = GoodbType.From(member.DslType);

        var clrType = RowColumns.ReadAs(member);

        return new ElementRead(
            selected < 0
                ? Select(column, new ColumnType(clrType, IsNullable: false), type)
                : selected,
            type,
            clrType,
            ColumnPresence.Always
        )
        {
            CSharp = member.CSharp,
        };
    }

    /// <summary>The columns as the select list of the elements.</summary>
    public IReadOnlyList<SqlSelectItem> Items =>
        [.. _expressions.Select((x, i) => new ExpressionItem(x) { ValueType = _types[i] })];

    public ResultValue ReadValue(
        SqlExpr value,
        GoodbType type,
        string clrType,
        ColumnPresence presence,
        CSharpType? converted = null
    )
    {
        var column = Select(
            value,
            new ColumnType(clrType, presence != ColumnPresence.Always),
            type
        );

        return new ElementRead(column, type, clrType, presence) { CSharp = converted };
    }

    public ResultValue IsAbsent(SqlExpr key, GoodbType type, string clrType) =>
        new ElementIsNull(Select(key, new ColumnType(clrType, IsNullable: true), type));

    public ResultValue ReadCollection(CollectionItem collection, string record) =>
        throw new System.NotSupportedException(
            "A collection inside a collection must be rejected by ShapeValidator (ORM037)."
        );

    private int Select(SqlExpr expression, ColumnType readAs, GoodbType? type = null)
    {
        var column = _expressions.Count;

        // A collection of values travels as a text of its own inside a collection of entities.
        var isCollection = type is { IsCollection: true };

        _expressions.Add(
            isCollection ? new CollectionTextExpr(expression, type!.Value) : expression
        );

        _types.Add(type);
        _readAs.Add(isCollection ? readAs with { Collection = type } : readAs);

        return column;
    }
}
