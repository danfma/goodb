using System.Linq;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>Writes an expression of a schema so that the lexer and the parser read it back to the same.</summary>
internal static class ExpressionText
{
    /// <summary>The expression, with the parentheses that it was written with.</summary>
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
            ParameterExpression x => x.Name,
            SessionExpression x => SessionExpression.Prefix + x.Name,
            LiteralExpression { Kind: LiteralKind.Text } x => TextLiteral.QuoteSchema(x.Text),
            LiteralExpression x => x.Text,
            _ => OfComputed(expression),
        };

    /// <summary>Whether <see cref="Of"/> has a form for it and for all that is in it.</summary>
    public static bool IsWritable(Expression expression) =>
        expression.DescendantsAndSelf().All(HasForm);

    /// <summary>The expression as a message shows it in a unit, or <c>…</c> where a part of it has no form here.</summary>
    public static string Shown(Expression expression) =>
        expression.DescendantsAndSelf().All(IsShown) ? Of(expression) : "…";

    private static bool IsShown(Expression expression) =>
        expression switch
        {
            ParameterExpression or SessionExpression => true,
            LiteralExpression { Kind: LiteralKind.Text } x => !HasEscape(x.Text),
            _ => HasForm(expression),
        };

    private static bool HasForm(Expression expression) =>
        expression
            is LogicalExpression
                or ComparisonExpression
                or ArithmeticExpression
                or BitExpression
                or CoalesceExpression
                or GroupedExpression
                or NotExpression
                or NegationExpression
                or PrefixExpression
                or NullTestExpression
                or MembershipExpression { Parameter: null }
                or NameExpression
                or LiteralExpression
                or FunctionExpression
                or ChoiceExpression
                or PropertyExpression
                or LikeExpression
                or JsonValueExpression { Keys.Count: 0 }
                or NullExpression;

    // A text of a unit has the escapes of C#, and one of a schema only that of a quote.
    private static bool HasEscape(string text) => text.Any(x => x == '\\' || char.IsControl(x));

    // What only the expression of an index holds (106).
    private static string OfComputed(Expression expression) =>
        expression switch
        {
            FunctionExpression x => $"{x.Written}({string.Join(", ", x.Arguments.Select(Of))})",
            ChoiceExpression x => $"{Of(x.Condition)} ? {Of(x.Then)} : {Of(x.Otherwise)}",
            PropertyExpression x => $"{Of(x.Receiver)}.{x.Name}",
            LikeExpression x => $"{Of(x.Operand)} like {Of(x.Pattern)}",
            JsonValueExpression { Keys.Count: 0 } x => $"{Of(x.Document)} as {x.TypeName}",
            NullExpression => "null",
            _ => throw new System.NotSupportedException(
                $"A schema holds no {expression.GetType().Name}."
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
