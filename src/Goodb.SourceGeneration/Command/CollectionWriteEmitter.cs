using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Writes a step of a mutation that changes collections with a table (048): its statement, which gives the rows of the
/// owner, and then the statements over the tables, of all those rows, in one batch (053). It opens nothing: who
/// calls it holds a transaction around both.
/// </summary>
internal sealed class CollectionWriteEmitter(
    SourceWriter writer,
    string cancellationToken,
    string suffix,
    IReadOnlyList<PolicedEntity> policed,
    bool readsValues,
    CollectionItemLocals items
)
{
    private const string Abs = "global::Goodb.Abstractions";
    private const string Enumerable = CollectionItemLocals.Enumerable;

    private string Owners => MethodScope.ReservedPrefix + "owners" + suffix;

    private string Batch => MethodScope.Batch + suffix;

    private string Owner => MethodScope.ReservedPrefix + "owner" + suffix;

    /// <summary>
    /// Writes the step, assigning its result, or the number of rows without one, to <paramref name="target"/>. A step
    /// that <paramref name="isUnseen"/> fails where it had to write a row and wrote none.
    /// </summary>
    public void Write(
        PlannedCommand step,
        StepResult result,
        string target,
        bool mayReturnNoRow,
        bool isUnseen
    )
    {
        WriteOwners(step, result);

        if (isUnseen && step.CountsARowThatHasToBe)
        {
            MissingRowWriter.WriteUnseen(writer, $"{Owners}.Count", step);
        }

        foreach (var write in step.Collections)
        {
            foreach (var bind in write.Statements.SelectMany(x => x.Binds).OfType<ItemsBind>())
            {
                items.Declare(bind);
            }
        }

        WriteStatements(step);
        WriteResult(step, result.Clr, target, mayReturnNoRow);
    }

    private void WriteOwners(PlannedCommand step, StepResult result)
    {
        var statement = MethodScope.Statement + suffix;

        SqlStatementWriter.Write(
            writer,
            statement,
            step.Statement,
            step.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        var parts = step
            .OwnerKey.Select(
                (x, i) =>
                    (
                        Type: ClrTypeOf(x.DslType),
                        Read: ColumnRead.FromRow(
                            x.DslType,
                            ClrTypeOf(x.DslType),
                            step.ResultColumns + i
                        )
                    )
            )
            .ToList();

        var row = step.Result is null ? "int" : result.Clr;
        var read = step.Result is null ? "0" : Body(result.Materializer!);
        var type = $"({row} Row, {string.Join(", ", parts.Select((x, i) => $"{x.Type} K{i}"))})";
        var values = $"({read}, {string.Join(", ", parts.Select(x => x.Read))})";
        var query = MethodScope.Query + suffix;

        writer.Line(
            $"var {query} = new {Abs}.Querying.CompiledQuery<{type}>({statement}, static reader => {values});"
        );

        writer.Line($"var {Owners} = new global::System.Collections.Generic.List<{type}>();");

        writer.Open(
            $"await foreach (var __row in global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait({UnitWriter.SessionName}.QueryAsync({query}, {cancellationToken}), false))"
        );
        writer.Line($"{Owners}.Add(__row);");
        writer.Close();
    }

    // What the lambda of a materializer gives for a row.
    private static string Body(string materializer) =>
        materializer.Substring(materializer.IndexOf("=> ", System.StringComparison.Ordinal) + 3);

    private void WriteStatements(PlannedCommand step)
    {
        writer.Line($"var {Batch} = new {Abs}.Querying.StatementBatch();");
        writer.Open($"foreach (var {Owner} in {Owners})");

        var number = 0;

        foreach (var statement in step.Collections.SelectMany(x => x.Statements))
        {
            var name = $"{MethodScope.Statement}{suffix}_{number++}";

            writer.Line($"var {name} = new {Abs}.Querying.SqlStatement(");

            DialectSwitch.WriteStatementArg(
                writer,
                "    ",
                UnitWriter.SessionName + ".Dialect",
                statement.Statement,
                ",",
                isAdmitted: true
            );

            writer.Line("    __writer =>").Line("    {");

            for (var i = 0; i < statement.Binds.Count; i++)
            {
                writer.Line($"        {Bound(step, statement.Binds[i], i + 1)};");
            }

            var initializer = SessionRequirements.Initializer(
                SessionRequirements.PolicedBy(statement.Statement, policed),
                SessionRequirements.CommandsOf(statement.Statement, policed),
                SessionRequirements.PolicedViewsOf(statement.Statement, policed),
                locksRows: false,
                readsValues
            );

            writer.Line($"    }}){initializer};");

            writer.Line($"{Batch}.AddCount({name});");
        }

        writer.Close();
        writer.Open($"if ({Owners}.Count > 0)");

        writer.Line(
            $"await {UnitWriter.SessionName}.ExecuteBatchAsync({Batch}, {cancellationToken}).ConfigureAwait(false);"
        );

        writer.Close();
    }

    private string Bound(PlannedCommand step, CollectionBind bind, int index) =>
        bind switch
        {
            OwnerKeyBind x =>
                $"__writer.Write({index}, {ValueConversion.Bind(step.OwnerKey[x.Part].DslType, $"{Owner}.K{x.Part}")})",
            ItemsBind x => $"__writer.WriteList({index}, {items.Of(x)})",
            CountBind x =>
                $"__writer.Write({index}, {Enumerable}.Count({BoundExpression.Parameter(x.Parameter)}))",
            _ => throw new System.NotSupportedException($"Unknown value: {bind}"),
        };

    private void WriteResult(PlannedCommand step, string clr, string target, bool mayReturnNoRow)
    {
        if (step.Result is null)
        {
            writer.Line($"{target} = {Owners}.Count;");

            return;
        }

        if (step.ReturnsRowList)
        {
            writer.Line($"{target} = {Owners}.ConvertAll(static x => x.Row);");

            return;
        }

        var otherwise = mayReturnNoRow
            ? $"default({clr}?)"
            : "throw new global::System.InvalidOperationException(\"Goodb: the command returned no row.\")";

        var row = mayReturnNoRow ? $"({clr}?){Owners}[0].Row" : $"{Owners}[0].Row";

        writer.Line($"{target} = {Owners}.Count > 0 ? {row} : {otherwise};");
    }

    private static string ClrTypeOf(string dslType) =>
        TypeMap.TryMap(dslType, out var clrType)
            ? clrType
            : throw new System.NotSupportedException($"No C# type for {dslType}.");
}
