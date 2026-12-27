using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>Writes what the method of an insert from a list (055) does that the method of one row does not.</summary>
internal static class ListInsertEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    private const string Item = "__item";

    private const string Row = "__row";

    /// <summary>The method of a mutation that is this one statement, which is not sent for an empty list.</summary>
    public static string Emit(
        PlannedMutation mutation,
        IReadOnlyList<PolicedEntity> policed,
        out RecordDeclaration? projection
    )
    {
        var step = mutation.Terminal;
        var command = step.Command;
        var result = StepResults.Of(step, command.ResultTypeName);
        var cancellationToken = UnitSignature.CancellationToken(command);

        projection = result.Projection;

        var w = MutationMethods.Open(mutation);
        UnitWriter.WriteUnavailable(w, mutation.Unavailable);
        ParameterGuards.Emit(w, mutation);
        EmitItemGuards(w, step);
        WriteNothingForNone(w, mutation, command.Rows!);
        MutationMethods.Require(w, [step], policed);
        SharedPartCheckWriter.Write(w, step.Checks);

        PreparedStatementWriter.Write(
            w,
            MethodScope.Statement,
            step.Statement,
            step.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues: SessionRequirements.ReadsValues([step.Binds])
        );

        if (result.Materializer is { } materializer)
        {
            WriteStream(w, result.Clr, materializer, cancellationToken);
        }
        else
        {
            w.Line($"return {Write(MethodScope.Statement, cancellationToken)};");
        }

        w.Close();

        return w.ToString().TrimEnd('\n');
    }

    /// <summary>Refuses a null list, a null item and a value of the wrong kind before anything is sent.</summary>
    public static void EmitItemGuards(SourceWriter w, PlannedCommand step)
    {
        if (step.Command.Rows is not { } rows)
        {
            return;
        }

        var list = MethodScope.Identifier(rows.Parameter);
        w.Line($"global::System.ArgumentNullException.ThrowIfNull({list});");
        w.Open($"foreach (var {Item} in {list})");
        w.Line($"global::System.ArgumentNullException.ThrowIfNull({Item});");

        var guards = step
            .Binds.Select(x =>
                x.Input is RowColumnInput column
                    ? GuardOfMember(x.Type, BoundExpression.ItemOf(column, Item), column.Converted)
                    : null
            )
            .OfType<string>()
            .Distinct();

        foreach (var guard in guards)
        {
            w.Line(guard);
        }

        w.Close();
    }

    /// <summary>
    /// The statement that refuses a <paramref name="value"/> of a record of the wrong kind, or null where the type takes
    /// any. The member may be absent, and an absent instant is not asked for its kind, nor given to a converter.
    /// </summary>
    public static string? GuardOfMember(GoodbType type, string value, ConvertedValue? converted)
    {
        if (ValueConversion.Guard(type.Name, value) is null)
        {
            return null;
        }

        if (converted is { MayBeNull: true })
        {
            return GuardOfPresent(
                type,
                value,
                ValueConversion.ToDatabase(converted.Type, "__present"),
                "__present"
            );
        }

        var held = converted is null ? value : ValueConversion.ToDatabase(converted.Type, value);

        return type.Name == "DateTime"
            ? GuardOfPresent(type, held, "__instant", "__instant")
            : $"{ValueConversion.Guard(type.Name, held)};";
    }

    // The name that a pattern declares is of the block that holds the statement, so that two guards do not clash.
    private static string GuardOfPresent(GoodbType type, string value, string asked, string name) =>
        $"{{ if ({value} is {{ }} {name}) {{ {ValueConversion.Guard(type.Name, asked)}; }} }}";

    /// <summary>An empty list writes no row, and nothing is sent for it.</summary>
    private static void WriteNothingForNone(
        SourceWriter w,
        PlannedMutation mutation,
        RowsFromList rows
    )
    {
        w.Open($"if ({MethodScope.Identifier(rows.Parameter)}.Count == 0)");
        w.Line(UnitSignature.StreamsRows(mutation) ? "yield break;" : "return 0;");
        w.Close();
    }

    /// <summary>Gives the rows of the statement one by one.</summary>
    private static void WriteStream(
        SourceWriter w,
        string clr,
        string materializer,
        string cancellationToken
    )
    {
        w.Line(Query(clr, materializer));
        w.Open($"await foreach (var {Row} in {Rows(cancellationToken)})");
        w.Line($"yield return {Row};");
        w.Close();
    }

    /// <summary>
    /// The statement in a run of its own of a mutation of several, whose rows are read before what holds the run commits.
    /// Only the last command of a mutation gives rows: the others give the count to <paramref name="target"/>.
    /// </summary>
    public static void WriteStep(
        SourceWriter w,
        RowsFromList rows,
        PlannedCommand step,
        StepResult result,
        string suffix,
        string target,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var list = MethodScope.Identifier(rows.Parameter);
        var statement = MethodScope.Statement + suffix;

        PreparedStatementWriter.Write(
            w,
            statement,
            step.Statement,
            step.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        if (result.Materializer is not { } materializer)
        {
            w.Line(
                $"{target} = {list}.Count == 0 ? 0 : {Write(statement, cancellationToken)};"
            );

            return;
        }

        w.Line(
            $"{target} = new global::System.Collections.Generic.List<{result.Clr}>();"
        );

        w.Open($"if ({list}.Count > 0)");
        w.Line(Query(result.Clr, materializer));
        w.Open($"await foreach (var {Row} in {Rows(cancellationToken)})");
        w.Line($"{MethodScope.Result}.Add({Row});");
        w.Close();
        w.Close();
    }

    /// <summary>Gives the rows that were read before the commit.</summary>
    public static void WriteRows(SourceWriter w)
    {
        w.Open($"foreach (var {Row} in {MethodScope.Result})");
        w.Line($"yield return {Row};");
        w.Close();
    }

    private static string Write(string statement, string cancellationToken) =>
        $"await {UnitWriter.SessionName}.ExecuteWriteAsync({statement}, {cancellationToken}).ConfigureAwait(false)";

    private static string Query(string clr, string materializer) =>
        $"var {MethodScope.Query} = new {Abs}.Querying.CompiledQuery<{clr}>({MethodScope.Statement}, {materializer});";

    private static string Rows(string cancellationToken) =>
        "global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait("
        + $"{UnitWriter.SessionName}.QueryAsync({MethodScope.Query}, {cancellationToken}), false)";
}
