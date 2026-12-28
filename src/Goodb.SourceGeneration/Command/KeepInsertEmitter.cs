using System.Collections.Generic;
using System.Linq;
using Goodb.PostgreSql;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Emits <c>on conflict (…) keep</c> (080 FR-014..FR-022): two statements in one <c>StatementBatch</c> (one round
/// trip on PostgreSQL; inside a transaction or savepoint on SQLite) that write nothing when the row already exists.
/// </summary>
internal static class KeepInsertEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    private const string DialectId = "global::Goodb.Abstractions.Providers.DialectId";

    private const string MissingRowMessage =
        "Goodb: 'on conflict … keep' neither inserted nor found the row.";

    /// <summary>Emits a standalone plain insert with <c>on conflict (…) keep</c>.</summary>
    public static string EmitPlain(
        PlannedMutation mutation,
        IReadOnlyList<PolicedEntity> policed,
        TargetDatabase database,
        out RecordDeclaration? projection
    )
    {
        var step = mutation.Terminal;
        var command = step.Command;
        var result = StepResults.Of(step, command.ResultTypeName);
        var cancellationToken = UnitSignature.CancellationToken(command);

        projection = result.Projection;

        var w = MutationMethods.Open(mutation, database);
        UnitWriter.WriteUnavailable(w, mutation.Unavailable);
        ParameterGuards.EmitRecordNullGuards(w, mutation);
        MutationMethods.Require(w, [step], policed);
        SharedPartCheckWriter.Write(w, step.Checks);

        WritePlain(
            w,
            step,
            result,
            suffix: string.Empty,
            local: null,
            isReturn: true,
            ownsTransaction: true,
            cancellationToken,
            policed,
            SessionRequirements.ReadsValues([step.Binds])
        );

        w.Close();

        return w.ToString().TrimEnd('\n');
    }

    /// <summary>Emits a plain <c>on conflict (…) keep</c> step inside a multi-command or atomic mutation.</summary>
    public static void WritePlainStep(
        SourceWriter w,
        PlannedCommand step,
        StepResult result,
        string suffix,
        string? local,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    ) =>
        WritePlain(
            w,
            step,
            result,
            suffix,
            local,
            isReturn: false,
            ownsTransaction: step.Command.Block is null,
            cancellationToken,
            policed,
            readsValues
        );

    /// <summary>
    /// Emits a list <c>on conflict (…) keep</c> (with or without <c>order by row</c>), returning directly when
    /// <paramref name="local"/> is null or assigning to <paramref name="local"/> inside a sequence.
    /// </summary>
    public static void WriteList(
        SourceWriter w,
        RowsFromList rows,
        PlannedCommand step,
        StepResult result,
        string materializer,
        string suffix,
        string? local,
        bool ownsTransaction,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var list = MethodScope.Identifier(rows.Parameter);
        var insertStatement = MethodScope.Statement + suffix;
        var selectStatement = MethodScope.Statement + suffix + "_kept";
        var batch = MethodScope.Batch + suffix;
        var collected = local is null ? MethodScope.Result : MethodScope.Rows + suffix;
        var kept = step.Kept!;

        PreparedStatementWriter.Write(
            w,
            insertStatement,
            step.Statement,
            step.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        PreparedStatementWriter.Write(
            w,
            selectStatement,
            kept.Statement,
            kept.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        w.Line($"var {batch} = new {Abs}.Querying.StatementBatch();");
        w.Line($"{batch}.AddCount({insertStatement});");

        w.Line(
            $"var {collected} = {batch}.AddRows<{result.Clr}>({selectStatement}, {materializer}, {list}.Count);"
        );

        ExecuteBatchAndValidate(
            w,
            batch,
            suffix,
            ownsTransaction,
            cancellationToken,
            $"{collected}.Count < {list}.Count",
            InsertRowFailureMarker.KeptRowMissingMessage
        );

        w.Line(local is null ? $"return {collected};" : $"{local} = {collected};");
    }

    private static void WritePlain(
        SourceWriter w,
        PlannedCommand step,
        StepResult result,
        string suffix,
        string? local,
        bool isReturn,
        bool ownsTransaction,
        string cancellationToken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var insertStatement = MethodScope.Statement + suffix;
        var selectStatement = MethodScope.Statement + suffix + "_kept";
        var batch = MethodScope.Batch + suffix;
        var inserted = MethodScope.Answer + suffix;
        var existing = MethodScope.Answer + suffix + "_kept";
        var kept = step.Kept!;
        var materializer = result.Materializer!;

        PreparedStatementWriter.Write(
            w,
            insertStatement,
            step.Statement,
            step.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        PreparedStatementWriter.Write(
            w,
            selectStatement,
            kept.Statement,
            kept.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        w.Line($"var {batch} = new {Abs}.Querying.StatementBatch();");

        w.Line(
            $"var {inserted} = {batch}.AddRow<{result.Clr}>({insertStatement}, {materializer}, mayGiveNoRow: true);"
        );

        w.Line(
            $"var {existing} = {batch}.AddRow<{result.Clr}>({selectStatement}, {materializer}, mayGiveNoRow: true);"
        );

        ExecuteBatchAndValidate(
            w,
            batch,
            suffix,
            ownsTransaction,
            cancellationToken,
            $"{inserted}.RowsAffected == 0 && {existing}.RowsAffected == 0",
            MissingRowMessage
        );

        var value = $"{inserted}.RowsAffected > 0 ? {inserted}.Value : {existing}.Value";

        if (isReturn)
        {
            w.Line($"return {value};");
        }
        else if (local is not null)
        {
            w.Line($"var {local} = {value};");
        }
    }

    private static void ExecuteBatchAndValidate(
        SourceWriter w,
        string batch,
        string suffix,
        bool ownsTransaction,
        string cancellationToken,
        string missingCondition,
        string missingMessage
    )
    {
        if (!ownsTransaction || !w.Renderers.Any(x => x.Database == DatabaseName.Sqlite))
        {
            w.Line(
                $"await {UnitWriter.SessionName}.ExecuteBatchAsync({batch}, {cancellationToken}).ConfigureAwait(false);"
            );

            WriteMissingCheck(w, missingCondition, missingMessage);

            return;
        }

        var tx = MethodScope.Transaction + "_command" + suffix;
        var disposal = MethodScope.Disposal + "_command" + suffix;

        w.Open($"if ({UnitWriter.SessionName}.Dialect == {DialectId}.Sqlite)");

        w.Line(
            $"var {tx} = await {UnitWriter.SessionName}.JoinOrBeginTransactionAsync({cancellationToken}).ConfigureAwait(false);"
        );

        w.Line(
            $"await using var {disposal} = global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait({tx}, false);"
        );

        w.Line(
            $"await {UnitWriter.SessionName}.ExecuteBatchAsync({batch}, {cancellationToken}).ConfigureAwait(false);"
        );

        WriteMissingCheck(w, missingCondition, missingMessage);
        w.Line($"await {tx}.CommitAsync({cancellationToken}).ConfigureAwait(false);");
        w.Close();
        w.Open("else");

        w.Line(
            $"await {UnitWriter.SessionName}.ExecuteBatchAsync({batch}, {cancellationToken}).ConfigureAwait(false);"
        );

        WriteMissingCheck(w, missingCondition, missingMessage);
        w.Close();
    }

    private static void WriteMissingCheck(
        SourceWriter w,
        string missingCondition,
        string missingMessage
    )
    {
        w.Open($"if ({missingCondition})");
        w.Line($"{UnitWriter.SessionName}.ForbidCommit();");
        w.Line($"throw new global::System.InvalidOperationException(\"{missingMessage}\");");
        w.Close();
    }
}
