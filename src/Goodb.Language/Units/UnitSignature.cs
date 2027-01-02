using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Units;

/// <summary>
/// The declaration in C# of the method of a unit, and what it is made of: the generator writes it, and a hover shows it.
/// </summary>
internal static class UnitSignature
{
    private const string PublicCancellationToken = "cancellationToken";
    private const string CancellationTokenType = "global::System.Threading.CancellationToken";

    public static string Of(QueryModel query, PlannedQuery plan, CatalogEntity? root)
    {
        // The declared order (016 FR-022), each with its default (100).
        var parameters = query.Parameters.Select(x => Declared(x) + DefaultOf(x));

        var result = ResultType(query, plan, root);

        var returned =
            query.WithoutFrom ? $"async global::System.Threading.Tasks.ValueTask<{result}>"
            : query.IsStream ? $"global::System.Collections.Generic.IAsyncEnumerable<{result}>"
            : query.GivesOneRow ? $"global::System.Threading.Tasks.ValueTask<{result}?>"
            : $"global::System.Threading.Tasks.ValueTask<global::System.Collections.Generic.IReadOnlyList<{result}>>";

        return Declaration(
            returned,
            query.Name,
            parameters,
            CancellationToken(query.Parameters.Select(x => x.Name))
        );
    }

    public static string Of(PlannedMutation mutation)
    {
        var step = mutation.Terminal;
        var command = step.Command;

        var clr = step.Result is { } shape
            ? ResultType(shape, step.Returned, step.Root, command.ResultTypeName)
            : "int";

        var optional = step.MayReturnNoRow ? "?" : string.Empty;

        // The rows of an insert from a list or a bounded update are returned as a list once written (055).
        var result = step.ReturnsRowList
            ? $"global::System.Collections.Generic.IReadOnlyList<{clr}>"
            : clr + optional;

        // Nothing is counted by a 'refresh' (099) or a call (110), nor returned.
        var returned = mutation.GivesNothing
            ? "async global::System.Threading.Tasks.ValueTask"
            : $"async global::System.Threading.Tasks.ValueTask<{result}>";

        return Declaration(
            returned,
            command.Name,
            command.Parameters.Select(Declared),
            CancellationToken(command)
        );
    }

    /// <summary>What each element (or the single row without <c>from</c>) of a query is.</summary>
    public static string ResultType(QueryModel query, PlannedQuery plan, CatalogEntity? root)
    {
        if (query.SelectsOneValue && plan.Shape?.ValueType is { } single)
        {
            return single.ClrName;
        }

        var projection = GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

        // 009: a shape or named values → nested immutable records, or the user's own type of 'into'.
        if (plan.Shape is not null)
        {
            return query.IntoType is { } into ? "global::" + into : projection;
        }

        if (query.SelectsOneValue)
        {
            var member = root!.Model.Properties.First(x =>
                x.Name == query.ProjectionFields[0].Name
            );

            return member.IsNullable ? member.ClrType + "?" : member.ClrType;
        }

        return query.IsProjection ? projection : root!.ClrName;
    }

    /// <summary>What a statement that returns rows gives for one.</summary>
    public static string ResultType(
        ReturningShape shape,
        ReturnedRow? returned,
        CatalogEntity root,
        string projectionName
    )
    {
        if (returned?.Plan.ValueType is { } value)
        {
            return value.ClrName;
        }

        if (shape.Kind == ReturningKind.Scalar)
        {
            var property = root.Model.Properties.First(x => x.Name == shape.Members[0].Name);

            return property.IsNullable ? property.ClrType + "?" : property.ClrType;
        }

        return shape.Kind == ReturningKind.Projection ? projectionName : root.ClrName;
    }

    public static string CancellationToken(CommandModel command) =>
        CancellationToken(
            command
                .Parameters.Select(x => x.Name)
                .Concat(command.Others.Select(x => x.Binding).OfType<string>())
        );

    /// <summary>
    /// The name of the method's cancellation token. Callers may pass it by name, so it changes only for a unit that
    /// declares that very name.
    /// </summary>
    public static string CancellationToken(IEnumerable<string> declaredNames) =>
        declaredNames.Contains(PublicCancellationToken)
            ? ReservedNames.Prefix + PublicCancellationToken
            : PublicCancellationToken;

    /// <summary>The C# identifier of a parameter or binding: escaped where C# gives the word another meaning.</summary>
    public static string Identifier(string name) =>
        name == "_"
        || CSharpLexicalRules.IsReservedKeyword(name)
        || CSharpLexicalRules.ContextualKeywords.Contains(name)
            ? "@" + name
            : name;

    private static string DefaultOf(QueryParameter parameter) =>
        parameter.Default switch
        {
            null => string.Empty,
            { Literal: { } literal } =>
                $" = {CSharpLiteral.Of(literal.Text, GoodbType.From(parameter.DslType))}",
            _ => " = default",
        };

    private static string Declared(QueryParameter parameter) =>
        $"{parameter.ClrType}{(parameter.MayBeMissing ? "?" : "")} {Identifier(parameter.Name)}";

    private static string Declaration(
        string returned,
        string unit,
        IEnumerable<string> parameters,
        string cancellationToken
    )
    {
        var all = parameters.Append($"{CancellationTokenType} {cancellationToken} = default");

        // 003: the authored snake_case unit name becomes a PascalCase C# method.
        return $"public {returned} {Naming.ToPascalCase(unit)}({string.Join(", ", all)})";
    }
}
