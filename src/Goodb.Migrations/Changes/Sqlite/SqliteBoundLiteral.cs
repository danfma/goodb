using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.StoredValues;

namespace Goodb.Migrations.Changes.Sqlite;

/// <summary>
/// What a data statement writes where the generated code binds a value: the literal of what the SQLite provider would
/// send, so that the column holds what a mutation stores in it.
/// </summary>
internal static class SqliteBoundLiteral
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Of(SqlBind bind)
    {
        var type = bind.Type.Name;

        return bind.Input switch
        {
            ElementInput x => Quoted(
                BoundValue.As(x.Value, ValueCollectionType.Of(type)!.Element, ArrayText.Instance)
            ),
            MapKeyInput x => Quoted(BoundValue.As(x.Value, x.Type.Name, KeyText.Instance)),
            MapValueInput x => Quoted(BoundValue.As(x.Value, x.Type.Name, JsonValueText.Instance)),
            InstantConstant x => SqliteRenderer.BareLiterals(InstantLiteral.Sql(x.Ticks)),
            LocalDateTimeConstant x => SqliteRenderer.BareLiterals(
                LocalDateTimeLiteral.Sql(x.Ticks)
            ),
            DateConstant x => SqliteRenderer.BareLiterals(DateLiteral.Sql(x.Value)),
            TimeConstant x => SqliteRenderer.BareLiterals(TimeLiteral.Sql(x.Ticks)),
            var x => BoundValue.As(x, type, LiteralText.Instance),
        };
    }

    private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

    // In parentheses where it has a sign, which after a minus would begin a comment.
    private static string Signed(string number) =>
        number.StartsWith('-') ? "(" + number + ")" : number;

    // With a point or an exponent, without which SQLite takes it as a whole number; it has no name for infinity.
    private static string Real(double value)
    {
        if (double.IsInfinity(value))
        {
            return value > 0 ? "9e999" : "(-9e999)";
        }

        var text = value.ToString("R", Invariant);

        return Signed(text.Contains('.') || text.Contains('E') ? text : text + ".0");
    }

    private sealed class LiteralText : IValueText
    {
        public static readonly LiteralText Instance = new();

        public string Of<T>(T value) =>
            value switch
            {
                string x => Quoted(x),
                char x => Quoted(x.ToString()),
                bool x => x ? "1" : "0",
                float x => Real(x),
                double x => Real(x),
                // As Microsoft.Data.Sqlite writes a decimal, a text with at least one digit after the point.
                decimal x => Quoted(x.ToString("0.0###########################", Invariant)),
                Guid x => UuidLiteral.Sql(x),
                _ => Signed(Convert.ToString(value, Invariant)!),
            };
    }

    private sealed class ArrayText : IValueText
    {
        public static readonly ArrayText Instance = new();

        public string Of<T>(T value) => ValueCollectionJson.Array<T>([value]);
    }

    private sealed class KeyText : IValueText
    {
        public static readonly KeyText Instance = new();

        public string Of<T>(T value) => ValueCollectionJson.Key(value);
    }

    private sealed class JsonValueText : IValueText
    {
        public static readonly JsonValueText Instance = new();

        public string Of<T>(T value) => ValueCollectionJson.Value(value);
    }
}
