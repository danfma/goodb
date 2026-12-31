using System.Linq;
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

    /// <summary>The expression of a <c>check</c>, with the parentheses that it was written with.</summary>
    public static string Of(Expression expression) =>
        expression switch
        {
            LogicalExpression x => Between(
                x.Left,
                x.Operator == LogicalOperator.And ? "&&" : "||",
                x.Right
            ),
            ComparisonExpression x => Between(x.Left, x.Operator.Symbol(), x.Right),
            ArithmeticExpression x => Between(
                x.Left,
                ArithmeticTranslator.Symbol(x.Operator),
                x.Right
            ),
            BitExpression x => Between(x.Left, ArithmeticTranslator.Symbol(x.Operator), x.Right),
            CoalesceExpression x => Between(x.Left, "??", x.Right),
            GroupedExpression x => $"({Of(x.Inner)})",
            NotExpression x => "!" + Of(x.Operand),
            NegationExpression x => Signed("-", Of(x.Operand)),
            PrefixExpression x => Signed(ArithmeticTranslator.Symbol(x.Operator), Of(x.Operand)),
            NullTestExpression x => Of(x.Operand) + (x.Negated ? " is not null" : " is null"),
            MembershipExpression { Parameter: null } x => Of(x.Operand)
                + (x.Negated ? " not in [" : " in [")
                + string.Join(", ", x.Items.Select(Of))
                + "]",
            NameExpression x => x.Path,
            SessionExpression x => SessionExpression.Prefix + x.Name,
            LiteralExpression x => Literal(x.Text, x.Kind == LiteralKind.Text),
            _ => throw new System.NotSupportedException(
                $"A check holds no {expression.GetType().Name}."
            ),
        };

    private static string Between(Expression left, string symbol, Expression right) =>
        $"{Of(left)} {symbol} {Of(right)}";

    // A sign before a sign or a number is set apart, or the two would read as something else.
    private static string Signed(string sign, string operand) =>
        operand.Length > 0 && (operand[0] is '-' or '+' || char.IsDigit(operand[0]))
            ? $"{sign} {operand}"
            : sign + operand;
}
