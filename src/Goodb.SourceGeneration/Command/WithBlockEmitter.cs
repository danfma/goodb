using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Emits the method of a mutation with a <c>with</c> block: its statements, in the runs that
/// <see cref="StatementRuns"/> cuts, and the transaction that holds them together.
/// </summary>
internal static class WithBlockEmitter
{
    private const string Abs = "global::Goodb.Abstractions";

    // 003 FR-021/FR-022: a `with`-block mutation — each binding is a statement of its own, then the terminal command
    // produces the unit result, all or none. The statements of a run that need nothing from the database between them
    // travel in one batch (053), and a mutation of one run needs no transaction of the generated method. `with`-bound
    // names flow into later commands as locals (e.g. a parent id into a child FK).
    internal static string Emit(
        PlannedMutation mutation,
        IReadOnlyList<PolicedEntity> policed,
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

        var w = MutationMethods.Open(mutation);

        UnitWriter.WriteUnavailable(w, mutation.Unavailable);

        MutationMethods.Require(
            w,
            [.. mutation.Bindings.Select(x => x.Step), mutation.Terminal],
            policed
        );

        // Of the unit and not of each statement, so that a refusal comes before the first write (067).
        var readsValues = SessionRequirements.ReadsValues(steps.Select(x => x.Step.Binds));

        var items = ParameterGuards.Emit(w, mutation);
        ListInsertEmitter.EmitItemGuards(w, mutation.Terminal);

        // What the caller gives is compared before anything runs; a key that a binding holds, once it is there.
        SharedPartCheckWriter.Write(
            w,
            [.. steps.SelectMany(x => x.Step.Checks).Where(x => !x.WaitsForABinding)]
        );

        // The statements over the items of a collection (048) come after the one that gives their owners.
        var isTransaction = runs.Count > 1 || steps.Any(x => x.Step.Collections.Count > 0);

        if (isTransaction)
        {
            w.Line(
                $"var {MethodScope.Transaction} = await {UnitWriter.SessionName}.JoinOrBeginTransactionAsync({cancellationToken}).ConfigureAwait(false);"
            );

            // Called as a static method: the extension form needs a using that the consumer may not have.
            w.Line(
                $"await using var {MethodScope.Disposal} = global::System.Threading.Tasks.TaskAsyncEnumerableExtensions.ConfigureAwait({MethodScope.Transaction}, false);"
            );
        }

        // The values of bindings that a later statement still takes from the database.
        var taken = new HashSet<string>(
            steps.SelectMany(x => StatementRuns.Needed(x.Step)),
            System.StringComparer.Ordinal
        );

        foreach (var run in runs)
        {
            var batched = run.Select(x => new StepToWrite(
                    x,
                    x.Binding is { } name
                        ? StepResults.Of(x.Step, methodName + "_" + name + "Result")
                        : result
                ))
                .ToList();

            foreach (var step in batched)
            {
                EmitChecksOfBindings(w, step.Run.Step);
            }

            if (batched[0].Run.Step.Collections.Count > 0)
            {
                EmitWithCollections(w, cancellationToken, batched[0], policed, readsValues, items);
            }
            else if (batched is [{ Run: { Step: { Command.Rows: { } rows } list } }])
            {
                ListInsertEmitter.WriteStep(
                    w,
                    rows,
                    list,
                    result,
                    cancellationToken,
                    policed,
                    readsValues
                );
            }
            else if (batched.Count == 1)
            {
                EmitAlone(w, cancellationToken, batched[0], policed, readsValues);
            }
            else
            {
                EmitBatch(w, cancellationToken, batched, taken, policed, readsValues);
            }
        }

        if (isTransaction)
        {
            w.Line(
                $"await {MethodScope.Transaction}.CommitAsync({cancellationToken}).ConfigureAwait(false);"
            );
        }

        if (UnitSignature.StreamsRows(mutation))
        {
            ListInsertEmitter.WriteRows(w);
        }
        else
        {
            w.Line($"return {MethodScope.Result};");
        }

        w.Close();
        return w.ToString().TrimEnd('\n');
    }

    // The statement of an owner, and those over the items of its collections (048).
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
            binding is null ? MethodScope.Result : MethodScope.Identifier(binding),
            mayReturnNoRow: binding is null && planned.Command.MayReturnNoRow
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
        foreach (var step in steps)
        {
            PreparedStatementWriter.Write(
                w,
                MethodScope.Statement + step.Suffix,
                step.Run.Step.Statement,
                step.Run.Step.Binds,
                UnitWriter.SessionName,
                policed,
                locksRows: false,
                readsValues
            );
        }

        var batch = MethodScope.Batch + steps[0].Suffix;

        w.Line($"var {batch} = new {Abs}.Querying.StatementBatch();");

        foreach (var step in steps)
        {
            var statement = MethodScope.Statement + step.Suffix;

            // A terminal command that may give no row is the only one that is let go without it.
            var mayGiveNoRow = step.Run.Binding is null && step.Run.Step.Command.MayReturnNoRow;

            var added =
                step.Run.Step.Result is null ? $"{batch}.AddCount({statement})"
                : mayGiveNoRow
                    ? $"{batch}.AddRow<{step.Result.Clr}?>({statement}, {step.Result.Materializer}, mayGiveNoRow: true)"
                : $"{batch}.AddRow<{step.Result.Clr}>({statement}, {step.Result.Materializer})";

            w.Line($"var {step.Answer} = {added};");
        }

        w.Line(
            $"await {UnitWriter.SessionName}.ExecuteBatchAsync({batch}, {cancellationToken}).ConfigureAwait(false);"
        );

        foreach (var step in steps)
        {
            var value = step.Run.Step.Result is null ? ".RowsAffected" : ".Value";

            if (step.Run.Binding is not { } binding)
            {
                w.Line($"var {MethodScope.Result} = {step.Answer}{value};");
            }
            else if (taken.Contains(binding))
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
        var local = binding is null ? MethodScope.Result : MethodScope.Identifier(binding);

        PreparedStatementWriter.Write(
            w,
            statement,
            planned.Statement,
            planned.Binds,
            UnitWriter.SessionName,
            policed,
            locksRows: false,
            readsValues
        );

        // A terminal command that may give no row is read as a query, which gives null without one.
        var call =
            binding is null && planned.Command.MayReturnNoRow ? FirstRow(w, step, cancellationToken)
            : planned.Result is null ? Write(statement, cancellationToken)
            : Command(w, step, cancellationToken);

        w.Line($"var {local} = {call};");
    }

    private static string FirstRow(SourceWriter w, StepToWrite step, string cancellationToken)
    {
        var query = MethodScope.Query + step.Suffix;

        w.Line(
            $"var {query} = new {Abs}.Querying.CompiledQuery<{step.Result.Clr}?>({MethodScope.Statement + step.Suffix}, {step.Result.Materializer});"
        );

        return MutationMethods.FirstRow(query, cancellationToken);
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

    // A statement of a mutation with what it gives, and the names of its locals.
    private sealed record StepToWrite(RunStep Run, StepResult Result)
    {
        public string Suffix => Run.Binding is { } name ? "_" + name : string.Empty;

        public string Answer => MethodScope.Answer + Suffix;
    }

    private static void EmitChecksOfBindings(SourceWriter w, PlannedCommand step) =>
        SharedPartCheckWriter.Write(w, [.. step.Checks.Where(x => x.WaitsForABinding)]);
}
