using System.Globalization;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Emits the method of a mutation of several statements, or with a block <c>atomic</c> (070): its statements, in the
/// runs that <see cref="StatementRuns"/> cuts, and what each block, and each command that takes several statements by
/// itself (048), opens and commits around its own.
/// </summary>
internal static class StatementSequenceEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    private const string JoinOrBegin = "JoinOrBeginTransactionAsync";

    // In front of the suffix of a command, so that what it opens has not the name of what a block does.
    private const string OfCommand = "_command";

    // 003 FR-021/FR-022: each command is a statement of its own, and the last one produces the unit result. The
    // statements of a run that need nothing from the database between them travel in one batch (053). Nothing is opened
    // around several commands but for a block (070). `with`-bound names flow into later commands as locals (e.g. a
    // parent id into a child FK).
    internal static string Emit(
        PlannedMutation mutation,
        IReadOnlyList<PolicedEntity> policed,
        SqlTexts texts,
        out RecordDeclaration? projection
    )
    {
        var terminal = mutation.Terminal.Command;
        var methodName = Naming.ToPascalCase(terminal.Name);
        var result = StepResults.Of(mutation.Terminal, terminal.ResultTypeName);
        var runs = StatementRuns.Of(mutation);
        var steps = runs.SelectMany(x => x).ToList();

        projection = result.Projection;

        var cancellationToken = UnitSignature.CancellationToken(terminal);

        var w = MutationMethods.Open(mutation, texts);

        UnitWriter.WriteUnavailable(w, mutation.Unavailable);

        if (mutation.UsesSkipLocked)
        {
            UnitWriter.WriteSkipLockedRefusal(w, terminal.Name);
        }

        UnitWriter.WriteNonNegative(w, mutation.NonNegative);

        MutationMethods.Require(w, [.. mutation.Statements], policed);

        // Before the first statement, also one outside of the block: nothing is sent of a mutation that is refused.
        if (mutation.RequiresTransaction)
        {
            w.Line($"{UnitWriter.SessionName}.RequireTransactionForCheckpoint();");
        }
        else if (mutation.LocksOutsideOfABlock)
        {
            RequiredTransaction.Write(w);
        }

        // Of the unit and not of each statement, so that a refusal comes before the first write (067).
        var readsValues = SessionRequirements.ReadsValues(
            steps.Select(x => x.Step.BindsWithKeptRead)
        );

        var items = ParameterGuards.Emit(w, mutation);
        // Of the statements as they run, where a binding that the caller gave is the value of the caller.
        MutationMethods.RequireTimeZones(w, [.. steps.Select(x => x.Step)]);
        ParameterGuards.EmitDecimalGuardsOfSession(w, mutation);

        foreach (var statement in mutation.Statements)
        {
            ListInsertEmitter.EmitItemGuards(w, statement);
        }

        // What the caller gives is compared before anything runs; a key that a binding holds, once it is there.
        SharedPartCheckWriter.Write(
            w,
            [.. steps.SelectMany(x => x.Step.Checks).Where(x => !x.WaitsForABinding)]
        );

        // The values of bindings that a later statement still takes from the database.
        var taken = new HashSet<string>(
            steps.SelectMany(x => StatementRuns.Needed(x.Step)),
            System.StringComparer.Ordinal
        );

        var written = 0;

        for (var i = 0; i < runs.Count; i++)
        {
            var block = StatementRuns.BlockOf(runs[i]);

            if (block is not null && IsFirstOfItsBlock(runs, i))
            {
                Open(w, OpeningOf(block), SuffixOf(block), cancellationToken);
            }

            var batched = runs[i]
                .Select(x => StepOf(x, ++written, methodName, result))
                .Where(x => !x.Run.Step.IsRefresh || SentRefresh.IsEver(w))
                .ToList();

            if (batched.Count > 0)
            {
                EmitRun(w, cancellationToken, batched, taken, policed, readsValues, items);
            }

            if (block is not null && IsLastOfItsBlock(runs, i))
            {
                Commit(w, SuffixOf(block), cancellationToken);
            }
        }

        if (!mutation.GivesNothing)
        {
            w.Line($"return {MethodScope.Result};");
        }
        else if (
            terminal.Block is null
            && mutation.Statements.All(x => x.IsRefresh)
            && !SentRefresh.IsEver(w)
        )
        {
            SentRefresh.WriteNothing(w);
        }

        w.Close();
        return w.ToString().TrimEnd('\n');
    }

    // The statement of an owner, and those over the items of its collections (048). They are one command for who wrote it,
    // so outside of a block they are all or nothing by themselves (070). A block of the caller holds them already.
    private static void EmitWithCollections(
        SourceWriter w,
        string cancellationToken,
        StepToWrite step,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues,
        CollectionItemLocals items
    )
    {
        var (binding, planned) = step.Run;
        var isByItself = planned.Command.Block is null;
        var suffix = OfCommand + step.Suffix;

        if (isByItself)
        {
            Open(w, JoinOrBegin, suffix, cancellationToken);
        }

        new CollectionWriteEmitter(
            w,
            cancellationToken,
            step.Suffix,
            policed,
            readsValues,
            items
        ).Write(
            planned,
            step.Result,
            step.Target,
            mayReturnNoRow: binding is null && planned.MayReturnNoRow,
            isUnseen: step.IsDropped
        );

        if (isByItself)
        {
            Commit(w, suffix, cancellationToken);
        }
    }

    private static bool IsFirstOfItsBlock(IReadOnlyList<IReadOnlyList<RunStep>> runs, int index) =>
        index == 0 || StatementRuns.BlockOf(runs[index - 1]) != StatementRuns.BlockOf(runs[index]);

    private static bool IsLastOfItsBlock(IReadOnlyList<IReadOnlyList<RunStep>> runs, int index) =>
        index == runs.Count - 1
        || StatementRuns.BlockOf(runs[index + 1]) != StatementRuns.BlockOf(runs[index]);

    private static void Commit(SourceWriter w, string suffix, string cancellationToken) =>
        w.Line(
            $"await {MethodScope.Transaction + suffix}.CommitAsync({cancellationToken}).ConfigureAwait(false);"
        );

    private static void EmitRun(
        SourceWriter w,
        string cancellationToken,
        IReadOnlyList<StepToWrite> steps,
        HashSet<string> taken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues,
        CollectionItemLocals items
    )
    {
        foreach (var step in steps)
        {
            EmitChecksOfBindings(w, step.Run.Step);
        }

        ParameterGuards.EmitDecimalGuardsOfBindings(w, steps.Select(x => x.Run.Step));

        if (steps[0].Run.Step.Collections.Count > 0)
        {
            EmitWithCollections(w, cancellationToken, steps[0], policed, readsValues, items);
        }
        else if (steps is [{ Run.Step: { Command.Rows: { } rows } list }])
        {
            ListInsertEmitter.WriteStep(
                w,
                rows,
                list,
                steps[0].Result,
                steps[0].Suffix,
                steps[0].Local,
                cancellationToken,
                policed,
                readsValues
            );
        }
        else if (steps is [{ Run.Step.Kept: not null }])
        {
            KeepInsertEmitter.WritePlainStep(
                w,
                steps[0].Run.Step,
                steps[0].Result,
                steps[0].Suffix,
                steps[0].Local,
                cancellationToken,
                policed,
                readsValues
            );
        }
        else if (steps.All(x => x.Run.Step.IsRefresh))
        {
            SentRefresh.Write(
                w,
                () => EmitTogether(w, cancellationToken, steps, taken, policed, readsValues)
            );
        }
        else
        {
            EmitTogether(w, cancellationToken, steps, taken, policed, readsValues);
        }
    }

    private static void EmitTogether(
        SourceWriter w,
        string cancellationToken,
        IReadOnlyList<StepToWrite> steps,
        HashSet<string> taken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        if (steps.Count == 1)
        {
            EmitAlone(w, cancellationToken, steps[0], policed, readsValues);
        }
        else
        {
            EmitBatch(w, cancellationToken, steps, taken, policed, readsValues);
        }
    }

    // Disposing what is opened without a commit, as on a failure, undoes what ran in it.
    private static void Open(
        SourceWriter w,
        string opening,
        string suffix,
        string cancellationToken
    )
    {
        var transaction = MethodScope.Transaction + suffix;

        w.Line(
            $"var {transaction} = await {UnitWriter.SessionName}.{opening}({cancellationToken}).ConfigureAwait(false);"
        );

        // Called as a static method: the extension form needs a using that the consumer may not have.
        w.Line(
            $"await using var {MethodScope.Disposal + suffix} = global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait({transaction}, false);"
        );
    }

    private static string OpeningOf(AtomicBlock block) =>
        block.Mode == AtomicMode.Checkpoint ? "BeginCheckpointAsync" : JoinOrBegin;

    private static string SuffixOf(AtomicBlock block) =>
        block.Ordinal == 0
            ? string.Empty
            : (block.Ordinal + 1).ToString(CultureInfo.InvariantCulture);

    private static StepToWrite StepOf(
        RunStep run,
        int position,
        string methodName,
        StepResult result
    )
    {
        if (run.IsTerminal)
        {
            // Of a mutation that gives nothing, the last statement is as the ones before it.
            return new StepToWrite(
                run,
                result,
                string.Empty,
                IsLast: !run.Step.Command.GivesNothing
            );
        }

        // The suffix of a binding starts with '_', so that of a command without a name is no binding's.
        var suffix = run.Binding is { } name
            ? "_" + name
            : position.ToString(CultureInfo.InvariantCulture);

        return new StepToWrite(
            run,
            StepResults.Of(run.Step, methodName + "_" + (run.Binding ?? suffix) + "Result"),
            suffix,
            IsLast: false
        );
    }

    // The statements of a run in one batch, and then the locals that the rest of the method reads.
    private static void EmitBatch(
        SourceWriter w,
        string cancellationToken,
        IReadOnlyList<StepToWrite> steps,
        HashSet<string> taken,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        // A batch of nothing else is sent, or not, whole.
        var isOfRefreshes = steps.All(x => x.Run.Step.IsRefresh);

        void WriteStatement(StepToWrite step) =>
            SqlStatementWriter.Write(
                w,
                MethodScope.Statement + step.Suffix,
                step.Run.Step.Statement,
                step.Run.Step.Binds,
                UnitWriter.SessionName,
                policed,
                locksRows: false,
                readsValues
            );

        foreach (var step in steps.Where(x => isOfRefreshes || !x.Run.Step.IsRefresh))
        {
            WriteStatement(step);
        }

        var batch = MethodScope.Batch + steps[0].Suffix;

        w.Line($"var {batch} = new {Abs}.Querying.StatementBatch();");

        foreach (var step in steps)
        {
            var statement = MethodScope.Statement + step.Suffix;

            if (step.Run.Step.IsRefresh && !isOfRefreshes)
            {
                SentRefresh.Write(
                    w,
                    () =>
                    {
                        WriteStatement(step);
                        w.Line($"{batch}.AddCount({statement});");
                    }
                );

                continue;
            }

            // A command whose result no name holds is the only one that is let go without a row.
            var mayGiveNoRow = step.Run.Binding is null && step.Run.Step.MayReturnNoRow;

            var added =
                step.Run.Step.Result is null ? $"{batch}.AddCount({statement})"
                : step.Run.Step.ReturnsRowList
                    ? $"{batch}.AddRows<{step.Result.Clr}>({statement}, {step.Result.Materializer})"
                : mayGiveNoRow
                    ? $"{batch}.AddRow<{step.Result.Clr}?>({statement}, {step.Result.Materializer}, mayGiveNoRow: true)"
                : $"{batch}.AddRow<{step.Result.Clr}>({statement}, {step.Result.Materializer})";

            w.Line(
                step.IsDropped && !step.IsUnseenInsert
                    ? $"{added};"
                    : $"var {step.Answer} = {added};"
            );
        }

        w.Line(
            $"await {UnitWriter.SessionName}.ExecuteBatchAsync({batch}, {cancellationToken}).ConfigureAwait(false);"
        );

        foreach (var step in steps.Where(x => x.IsUnseenInsert))
        {
            MissingRowWriter.WriteUnseen(w, $"{step.Answer}.RowsAffected", step.Run.Step);
        }

        foreach (var step in steps)
        {
            var value =
                step.Run.Step.Result is null ? ".RowsAffected"
                : step.Run.Step.ReturnsRowList ? string.Empty
                : ".Value";

            if (step.IsLast)
            {
                w.Line($"var {MethodScope.Result} = {step.Answer}{value};");
            }
            else if (step.Run.Binding is { } binding && taken.Contains(binding))
            {
                w.Line($"var {MethodScope.Identifier(binding)} = {step.Answer}{value};");
            }
        }
    }

    // A run of one statement is sent as a statement, not as a batch, to a local of its own (FR-022).
    private static void EmitAlone(
        SourceWriter w,
        string cancellationToken,
        StepToWrite step,
        IReadOnlyList<PolicedEntity> policed,
        bool readsValues
    )
    {
        var (binding, planned) = step.Run;
        var statement = MethodScope.Statement + step.Suffix;

        SqlStatementWriter.Write(
            w,
            statement,
            planned.Statement,
            planned.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        // A command that may give no row, and whose result no name holds, is read as a query, which gives null without one.
        var call =
            planned.ReturnsRowList ? ReadList(w, step, cancellationToken)
            : binding is null && planned.MayReturnNoRow ? RowOrNull(w, step, cancellationToken)
            : planned.Result is null ? Write(statement, cancellationToken)
            : Command(w, step, cancellationToken);

        if (step.IsUnseenInsert)
        {
            MissingRowWriter.WriteUnseen(w, call, planned);

            return;
        }

        w.Line(step.IsDropped ? $"{call};" : $"{step.Target} = {call};");
    }

    private static string ReadList(SourceWriter w, StepToWrite step, string cancellationToken)
    {
        var query = MethodScope.Query + step.Suffix;

        w.Line(
            $"var {query} = new {Abs}.Querying.CompiledQuery<{step.Result.Clr}>({MethodScope.Statement + step.Suffix}, {step.Result.Materializer});"
        );

        return $"await {UnitWriter.SessionName}.QueryListAsync({query}, {cancellationToken}).ConfigureAwait(false)";
    }

    private static string RowOrNull(SourceWriter w, StepToWrite step, string cancellationToken)
    {
        var query = MethodScope.Query + step.Suffix;

        w.Line(
            $"var {query} = new {Abs}.Querying.CompiledQuery<{step.Result.Clr}?>({MethodScope.Statement + step.Suffix}, {step.Result.Materializer});"
        );

        return MutationMethods.RowOrNull(query, cancellationToken);
    }

    // The count of the rows that the statement changed.
    private static string Write(string statement, string cancellationToken) =>
        $"await {UnitWriter.SessionName}.ExecuteWriteAsync({statement}, {cancellationToken}).ConfigureAwait(false)";

    private static string Command(SourceWriter w, StepToWrite step, string cancellationToken)
    {
        var command = MethodScope.Command + step.Suffix;

        w.Line(
            $"var {command} = new {Abs}.Querying.CompiledCommand<{step.Result.Clr}>({MethodScope.Statement + step.Suffix}, {step.Result.Materializer});"
        );

        return $"await {UnitWriter.SessionName}.ExecuteCommandAsync({command}, {cancellationToken}).ConfigureAwait(false)";
    }

    private static void EmitChecksOfBindings(SourceWriter w, PlannedCommand step) =>
        SharedPartCheckWriter.WriteAfterAStatement(
            w,
            [.. step.Checks.Where(x => x.WaitsForABinding)]
        );

    // A statement of a mutation with what it gives, and the names of its locals.
    private sealed record StepToWrite(RunStep Run, StepResult Result, string Suffix, bool IsLast)
    {
        /// <summary>Whether no name holds what it gives and it is not the result of the mutation.</summary>
        public bool IsDropped => !IsLast && Run.Binding is null;

        /// <summary>Whether it is an insert that has to write its row, and nobody sees whether it did.</summary>
        public bool IsUnseenInsert => IsDropped && Run.Step.CountsARowThatHasToBe;

        public string Answer => MethodScope.Answer + Suffix;

        /// <summary>The local that holds the value, or null when no one reads it.</summary>
        public string? Local =>
            IsDropped ? null
            : IsLast ? MethodScope.Result
            : MethodScope.Identifier(Run.Binding!);

        /// <summary>What the value is assigned to: a new local, or nothing when no one reads it.</summary>
        public string Target => Local is { } local ? $"var {local}" : "_";
    }
}
