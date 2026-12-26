using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>Writes the method, and the record, of a query without <c>from</c> (042).</summary>
internal static class CallQueryEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    public static string Method(QueryModel query, PlannedCallQuery plan)
    {
        var methodName = Naming.ToPascalCase(query.Name);
        var resultType = ResultType(query, plan);

        var declared = string.Join(
            ", ",
            query.Parameters.Select(x => $"{x.ClrType} {MethodScope.Identifier(x.Name)}")
        );

        var parameterList = declared.Length > 0 ? declared + ", " : string.Empty;
        var cancellationToken = UnitSignature.CancellationToken(
            query.Parameters.Select(x => x.Name)
        );

        var writer = new SourceWriter().Open(
            $"public global::System.Collections.Generic.IAsyncEnumerable<{resultType}> {methodName}({parameterList}global::System.Threading.CancellationToken {cancellationToken} = default)"
        );

        UnitWriter.WriteUnavailable(writer, plan.Unavailable);

        PreparedStatementWriter.Write(
            writer,
            MethodScope.Statement,
            plan.Statement,
            plan.Binds,
            UnitWriter.SessionName
        );

        writer
            .Line(
                $"var {MethodScope.Query} = new {Abs}.Querying.CompiledQuery<{resultType}>({MethodScope.Statement}, {Materializer(query, plan)});"
            )
            .Line(
                $"return {UnitWriter.SessionName}.QueryAsync({MethodScope.Query}, {cancellationToken});"
            )
            .Close();

        return writer.ToString().TrimEnd('\n');
    }

    /// <summary>The record of the named values, or null for a query that selects one.</summary>
    public static string? Record(QueryModel query, PlannedCallQuery plan)
    {
        if (query.SelectsOneValue)
        {
            return null;
        }

        var members = plan.Values.Select(x => $"{ClrType(x)} {Naming.ToPascalCase(x.Name)}");

        return $"public sealed record {ResultType(query, plan)}({string.Join(", ", members)});";
    }

    private static string ResultType(QueryModel query, PlannedCallQuery plan) =>
        query.SelectsOneValue
            ? ClrType(plan.Values[0])
            : GroupName.ResultTypeName(query.Group, Naming.ToPascalCase(query.Name));

    private static string Materializer(QueryModel query, PlannedCallQuery plan)
    {
        var reads = plan.Values.Select(Read).ToList();

        return query.SelectsOneValue
            ? $"static reader => {reads[0]}"
            : $"static reader => new {ResultType(query, plan)}({string.Join(", ", reads)})";
    }

    private static string Read(CalledValue value, int ordinal)
    {
        var read = ColumnRead.FromRow(value.DslType, TypeOf(value.DslType), ordinal);

        return value.CanBeNull ? $"reader.IsNull({ordinal}) ? null : {read}" : read;
    }

    private static string ClrType(CalledValue value) =>
        value.CanBeNull ? TypeOf(value.DslType) + "?" : TypeOf(value.DslType);

    private static string TypeOf(string dslType) =>
        TypeMap.TryMap(dslType, out var clrType)
            ? clrType
            : throw new System.InvalidOperationException($"No CLR type for '{dslType}'.");
}
