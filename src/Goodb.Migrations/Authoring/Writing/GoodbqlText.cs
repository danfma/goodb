using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring.Writing;

/// <summary>Writes values and expressions so that the lexer and the parser read them back to the same.</summary>
internal static class GoodbqlText
{
    /// <summary>A text in quotes.</summary>
    public static string Quoted(string value) => TextLiteral.QuoteSchema(value);

    /// <summary>A literal, which the clock is not.</summary>
    public static string Literal(string text, bool isString) => isString ? Quoted(text) : text;

    public static string Of(MemberDefault value) =>
        value switch
        {
            { Session: { } session } => SessionExpression.Prefix + session,
            { IsNow: true, IsClockHidden: true } => LanguageFunctions.Now.Qualified + "()",
            { IsNow: true } => MemberDefault.Clock,
            { Call: not null } => value.Text,
            _ => Literal(value.Text, value.IsString),
        };

    /// <summary>An expression, with the parentheses that it was written with.</summary>
    public static string Of(Expression expression) => ExpressionText.Of(expression);
}
