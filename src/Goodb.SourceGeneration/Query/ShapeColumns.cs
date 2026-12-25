using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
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
/// The columns a shape selects, each paired with the C# expression that reads it: from the current row, or from
/// the current element of a collection.
/// </summary>
internal interface IShapeColumns
{
    /// <summary>Selects a column and returns the expression that reads it.</summary>
    string Read(ColumnExpr column, PropertyModel member, ColumnPresence presence);

    /// <summary>Selects a value and returns the expression that reads it.</summary>
    string ReadValue(SqlExpr value, GoodbType type, string clrType, bool canBeNull);

    /// <summary>Selects a reference's key and returns the expression that tells whether the reference is absent.</summary>
    string IsAbsent(SqlExpr key, string clrType);

    /// <summary>Selects a collection and returns the expression that reads it with <paramref name="readerMethod"/>.</summary>
    string ReadCollection(CollectionItem collection, string readerMethod);
}

/// <summary>Columns read from the row by ordinal.</summary>
internal sealed class RowColumns : IShapeColumns
{
    private readonly List<SqlSelectItem> _items = [];
    private int _nextOrdinal;

    public IReadOnlyList<SqlSelectItem> Items => _items;

    public string Read(ColumnExpr column, PropertyModel member, ColumnPresence presence)
    {
        var item = new ExpressionItem(column) { DistinctAs = GoodbType.From(member.DslType) };
        var ordinal = Select(item, width: 1);

        var read = ValueConversion.Read(
            member.DslType,
            $"reader.GetValue<{member.ClrType}>({ordinal})"
        );

        return presence == ColumnPresence.Optional
            ? $"reader.IsNull({ordinal}) ? null : {read}"
            : read;
    }

    public string ReadValue(SqlExpr value, GoodbType type, string clrType, bool canBeNull)
    {
        var ordinal = Select(new ExpressionItem(value) { DistinctAs = type }, width: 1);
        var read = ValueConversion.Read(type, $"reader.GetValue<{clrType}>({ordinal})");

        return canBeNull ? $"reader.IsNull({ordinal}) ? null : {read}" : read;
    }

    public string IsAbsent(SqlExpr key, string clrType) =>
        $"reader.IsNull({Select(new ExpressionItem(key), width: 1)})";

    public string ReadCollection(CollectionItem collection, string readerMethod) =>
        $"{readerMethod}(reader.GetCollection({Select(collection, collection.Columns.Count)}))";

    private int Select(SqlSelectItem item, int width)
    {
        var ordinal = _nextOrdinal;
        _items.Add(item);
        _nextOrdinal += width;

        return ordinal;
    }
}

/// <summary>Columns of a collection: each is read whole into a local array, then indexed by element.</summary>
internal sealed class ElementColumns : IShapeColumns
{
    private readonly List<SqlExpr> _expressions = [];
    private readonly List<GoodbType?> _types = [];
    private readonly List<string> _declarations = [];

    public IReadOnlyList<SqlExpr> Expressions => _expressions;

    /// <summary>The statements that read every column, in the order they were selected.</summary>
    public IReadOnlyList<string> Declarations => _declarations;

    public string Read(ColumnExpr column, PropertyModel member, ColumnPresence presence)
    {
        var clrType = member.ClrType;
        var type = GoodbType.From(member.DslType);

        if (presence == ColumnPresence.Always)
        {
            return ValueConversion.Read(member.DslType, Select(column, clrType, type));
        }

        var value = Select(column, clrType + "?", type);

        return presence == ColumnPresence.Optional
                ? ValueConversion.Read(member.DslType, value, isNullable: true)
            : clrType == "string" ? value + "!"
            : ValueConversion.Read(member.DslType, value + "!.Value");
    }

    /// <summary>The key of a map, which is selected once though the element may show the member too.</summary>
    public string ReadKey(ColumnExpr column, PropertyModel member)
    {
        var selected = _expressions.IndexOf(column);

        return ValueConversion.Read(
            member.DslType,
            selected < 0
                ? Select(column, member.ClrType, GoodbType.From(member.DslType))
                : $"column{selected}[i]"
        );
    }

    /// <summary>The columns as the select list of the elements.</summary>
    public IReadOnlyList<SqlSelectItem> Items =>
        [.. _expressions.Select((x, i) => new ExpressionItem(x) { DistinctAs = _types[i] })];

    public string ReadValue(SqlExpr value, GoodbType type, string clrType, bool canBeNull)
    {
        var read = Select(value, canBeNull ? clrType + "?" : clrType, type);

        return ValueConversion.Read(type, read, isNullable: canBeNull);
    }

    public string IsAbsent(SqlExpr key, string clrType) => Select(key, clrType + "?") + " is null";

    public string ReadCollection(CollectionItem collection, string readerMethod) =>
        throw new System.NotSupportedException(
            "A collection inside a collection must be rejected by ShapeValidator (ORM037)."
        );

    private string Select(SqlExpr expression, string clrType, GoodbType? type = null)
    {
        var name = $"column{_expressions.Count}";
        _expressions.Add(expression);
        _types.Add(type);
        _declarations.Add($"var {name} = rows.ReadColumn<{clrType}>();");

        return name + "[i]";
    }
}
