using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Query;

/// <summary>Writes the method, and the record, of a query without <c>from</c> (042).</summary>
internal static class CallQueryEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    public static string Method(
        QueryModel query,
        PlannedCallQuery plan,
        IReadOnlyList<PolicedEntity> policed
    )
    {
        var resultType = UnitSignature.ResultType(query, plan);

        var cancellationToken = UnitSignature.CancellationToken(
            query.Parameters.Select(x => x.Name)
        );

        var writer = new SourceWriter().Open(UnitSignature.Of(query, plan));

        UnitWriter.WriteUnavailable(writer, plan.Unavailable);

        SessionRequirements.Write(
            writer,
            [(plan.Statement, plan.Binds)],
            policed,
            UnitWriter.SessionName
        );

        PreparedStatementWriter.Write(
            writer,
            MethodScope.Statement,
            plan.Statement,
            plan.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues: SessionRequirements.ReadsValues([plan.Binds])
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

        var members = plan.Values.Select(x => $"{x.ClrType} {Naming.ToPascalCase(x.Name)}");

        return $"public sealed partial record {UnitSignature.ResultType(query, plan)}({string.Join(", ", members)});";
    }

    private static string Materializer(QueryModel query, PlannedCallQuery plan)
    {
        var reads = plan.Values.Select(Read).ToList();

        return query.SelectsOneValue
            ? $"static reader => {reads[0]}"
            : $"static reader => new {UnitSignature.ResultType(query, plan)}({string.Join(", ", reads)})";
    }

    private static string Read(CalledValue value, int ordinal)
    {
        var read = ColumnRead.FromRow(value.DslType, value.ValueClrType, ordinal);

        return value.CanBeNull ? $"reader.IsNull({ordinal}) ? null : {read}" : read;
    }
}
