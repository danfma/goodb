using System;
using System.Globalization;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// What a statement of PostgreSQL writes where the generated code binds a value: a literal of the type that the value is
/// bound as, so that PostgreSQL resolves the statement as it does with the parameter. A data statement of a migration
/// (031) and the query of a view (099) have no parameters.
/// </summary>
internal static class PostgreSqlWrittenLiteral
{
    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    public static string Of(SqlBind bind)
    {
        var type = bind.Type.Name;

        return bind.Input switch
        {
            ElementInput x => "ARRAY["
                + Scalar(x.Value, ValueCollectionType.Of(type)!.Element)
                + "]",
            MapKeyInput x => Text(WrittenConstant.Key(x.Value, x.Type.Name), type),
            MapValueInput x => Text(WrittenConstant.Json(x.Value, x.Type.Name), type),
            _ => Scalar(bind.Input, type),
        };
    }

    private static string Scalar(SqlInput input, string type) =>
        input switch
        {
            BooleanConstant x => x.Value ? "TRUE" : "FALSE",
            InstantConstant x => InstantLiteral.Sql(x.Ticks),
            LocalDateTimeConstant x => LocalDateTimeLiteral.Sql(x.Ticks),
            DateConstant x => DateLiteral.Sql(x.Value),
            TimeConstant x => TimeLiteral.Sql(x.Ticks),
            TextConstant x => Text(x.Text, type),
            CharConstant x => Text(x.Value.ToString(), type),
            NumberConstant x => Text(x.Text, type),
            UuidConstant x => Text(x.Value.ToString("D", CultureInfo.InvariantCulture), type),
            _ => throw new NotSupportedException(
                $"No literal of {type} is written for {input.GetType().Name}."
            ),
        };

    // A type whose parameter the renderer casts is given that cast after the literal.
    private static string Text(string text, string type)
    {
        var literal = "'" + text.Replace("'", "''") + "'";

        return Renderer.ParameterCast(type).Length > 0
            ? literal
            : literal + "::" + Renderer.TypeName(type);
    }
}
