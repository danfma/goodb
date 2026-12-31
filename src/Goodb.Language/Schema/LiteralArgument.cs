using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A literal that a call of the schema gives to a parameter of a function (066, 101).</summary>
internal static class LiteralArgument
{
    /// <summary>Its SQL, as that of the literal <c>@default</c> of a member of the type of the parameter.</summary>
    public static SqlExpr Of(FunctionParameter parameter, LiteralExpression literal) =>
        new FilledExpr(ColumnDefaults.Of(Holding(parameter, literal))!);

    /// <summary>Why the parameter does not take it, or null.</summary>
    public static string? ProblemOf(
        DatabaseFunction function,
        FunctionParameter parameter,
        LiteralExpression literal
    )
    {
        var holder = Holding(parameter, literal);

        return ConstraintArguments.DefaultProblem(holder, holder.Default!) is null
            ? null
            : $"'{parameter.Name}' of '{function.Name}' is a {parameter.DslType}, and '{literal.Text}' is not written as one";
    }

    // A member of the type of the parameter, whose '@default' is the literal given to it.
    private static PropertyModel Holding(FunctionParameter parameter, LiteralExpression literal) =>
        new(
            parameter.Name,
            parameter.DslType,
            parameter.DslType,
            IsNullable: false,
            IsPrimary: false,
            IsConcurrency: false
        )
        {
            Default = new MemberDefault(
                literal.Text,
                literal.Kind == LiteralKind.Text,
                IsNow: false,
                literal.Location
            ),
        };
}
