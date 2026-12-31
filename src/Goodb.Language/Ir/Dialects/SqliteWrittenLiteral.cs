using System;
using System.Globalization;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// What a statement of SQLite writes where the generated code binds a value: the literal of what the SQLite provider
/// would send, so that a column holds, and is compared with, what a mutation stores in it. A data statement of a
/// migration (031) and the query of a view (099) have no parameters.
/// </summary>
internal static class SqliteWrittenLiteral
{
    // SQLite has no name for infinity, and reads this as one.
    private const string Infinity = "9e999";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Of(SqlBind bind)
    {
        var type = bind.Type.Name;

        return bind.Input switch
        {
            ElementInput x => Quoted(
                "[" + WrittenConstant.Json(x.Value, ValueCollectionType.Of(type)!.Element) + "]"
            ),
            MapKeyInput x => Quoted(WrittenConstant.Key(x.Value, x.Type.Name)),
            MapValueInput x => Quoted(WrittenConstant.Json(x.Value, x.Type.Name)),
            InstantConstant x => SqliteRenderer.BareLiterals(InstantLiteral.Sql(x.Ticks)),
            LocalDateTimeConstant x => SqliteRenderer.BareLiterals(
                LocalDateTimeLiteral.Sql(x.Ticks)
            ),
            DateConstant x => SqliteRenderer.BareLiterals(DateLiteral.Sql(x.Value)),
            TimeConstant x => SqliteRenderer.BareLiterals(TimeLiteral.Sql(x.Ticks)),
            TextConstant x => Quoted(x.Text),
            CharConstant x => Quoted(x.Value.ToString()),
            BooleanConstant x => x.Value ? "1" : "0",
            UuidConstant x => UuidLiteral.Sql(x.Value),
            NumberConstant x => Number(x.Text, type),
            var x => throw new NotSupportedException(
                $"No literal of {type} is written for {x.GetType().Name}."
            ),
        };
    }

    private static string Number(string text, string type) =>
        type switch
        {
            "Float" => Real(float.Parse(text, NumberStyles.Float, Invariant)),
            "Double" => Real(double.Parse(text, NumberStyles.Float, Invariant)),
            // The text that the driver stores one as, which has at least one place.
            "Decimal" => Quoted(
                decimal.Parse(text, NumberStyles.Float, Invariant)
                    .ToString("0.0###########################", Invariant)
            ),
            _ => Signed(long.Parse(text, Invariant).ToString(Invariant)),
        };

    private static string Quoted(string text) => "'" + text.Replace("'", "''") + "'";

    // In parentheses where it has a sign, which after a minus would begin a comment.
    private static string Signed(string number) =>
        number.StartsWith("-", StringComparison.Ordinal) ? "(" + number + ")" : number;

    // With a point or an exponent, without which SQLite takes it as a whole number.
    private static string Real(double value)
    {
        if (double.IsInfinity(value))
        {
            return value > 0 ? Infinity : Signed("-" + Infinity);
        }

        var text = value.ToString("R", Invariant);

        return Signed(text.Contains(".") || text.Contains("E") ? text : text + ".0");
    }
}
