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

    public static string Of(QueryModel query, PlannedQuery plan, CatalogEntity root)
    {
        // The declared order (016 FR-022); optional value types become nullable and default to null.
        var parameters = query.Parameters.Select(x =>
            x.IsOptional
                ? $"{x.ClrType}? {Identifier(x.Name)} = default"
                : $"{x.ClrType} {Identifier(x.Name)}"
        );

        var returned =
            $"global::System.Collections.Generic.IAsyncEnumerable<{ResultType(query, plan, root)}>";

        return Declaration(
            returned,
            query.Name,
            parameters,
            CancellationToken(query.Parameters.Select(x => x.Name))
        );
    }

    /// <summary>As the other overload, for a query without <c>from</c>, which takes no optional parameter.</summary>
    public static string Of(QueryModel query, PlannedCallQuery plan) =>
        Declaration(
            $"global::System.Collections.Generic.IAsyncEnumerable<{ResultType(query, plan)}>",
            query.Name,
            query.Parameters.Select(x => $"{x.ClrType} {Identifier(x.Name)}"),
            CancellationToken(query.Parameters.Select(x => x.Name))
        );

    public static string Of(PlannedMutation mutation)
    {
        var step = mutation.Terminal;
        var command = step.Command;

        var clr = step.Result is { } shape
            ? shape.Kind == ReturningKind.Key
                ? KeyType(step.Root)
                : ResultType(shape, step.Root, command.ResultTypeName)
            : "int";

        var optional = command.MayReturnNoRow ? "?" : string.Empty;

        return Declaration(
            $"async global::System.Threading.Tasks.ValueTask<{clr}{optional}>",
            command.Name,
            command.Parameters.Select(x => $"{x.ClrType} {Identifier(x.Name)}"),
            CancellationToken(command)
        );
    }

    /// <summary>What each element of a query is.</summary>
    public static string ResultType(QueryModel query, PlannedQuery plan, CatalogEntity root)
    {
        var projection = GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

        // 009: a shape or named values → nested immutable records, or the user's own type of 'into'.
        if (plan.Shape is not null)
        {
            return query.IntoType is { } into ? "global::" + into : projection;
        }

        return query.IsProjection ? projection : root.ClrName;
    }

    /// <summary>What the one row of a query without <c>from</c> is.</summary>
    public static string ResultType(QueryModel query, PlannedCallQuery plan) =>
        query.SelectsOneValue
            ? plan.Values[0].ClrType
            : GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

    /// <summary>What a statement that returns rows gives for one.</summary>
    public static string ResultType(ReturningShape shape, CatalogEntity root, string projectionName)
    {
        if (shape.Kind == ReturningKind.Scalar)
        {
            var property = root.Model.Properties.First(x => x.Name == shape.Members[0].Name);

            return property.IsNullable ? property.ClrType + "?" : property.ClrType;
        }

        return shape.Kind == ReturningKind.Projection ? projectionName : root.ClrName;
    }

    /// <summary>What an insert gives for the composite key of its row.</summary>
    public static string KeyType(CatalogEntity root) => EntityKeyProperties.TypeName(root.ClrName);

    public static string CancellationToken(CommandModel command) =>
        CancellationToken(
            command.Parameters.Select(x => x.Name).Concat(command.Bindings.Select(x => x.Name))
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
