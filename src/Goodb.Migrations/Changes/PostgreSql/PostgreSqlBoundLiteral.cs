using System.Globalization;
using Goodb.Abstractions.Mapping;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.StoredValues;

namespace Goodb.Migrations.Changes.PostgreSql;

/// <summary>
/// What a data statement writes where the generated code binds a value: a literal of the type that the value is bound
/// as, so that PostgreSQL resolves the statement as it does with the parameter.
/// </summary>
internal static class PostgreSqlBoundLiteral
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
            MapKeyInput x => Text(BoundValue.As(x.Value, x.Type.Name, KeyText.Instance), type),
            MapValueInput x => Text(BoundValue.As(x.Value, x.Type.Name, JsonText.Instance), type),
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
    private static string Text(string text, string type) =>
        Renderer.ParameterCast(type).Length > 0
            ? PostgreSqlText.Literal(text)
            : PostgreSqlText.Literal(text) + "::" + Renderer.TypeName(type);

    private sealed class KeyText : IValueText
    {
        public static readonly KeyText Instance = new();

        public string Of<T>(T value) => ValueCollectionJson.Key(value);
    }

    private sealed class JsonText : IValueText
    {
        public static readonly JsonText Instance = new();

        public string Of<T>(T value) => ValueCollectionJson.Value(value);
    }
}
