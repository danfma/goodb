using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Command;

/// <summary>A statement of a mutation, and the name of its <c>with</c> binding, if it has one.</summary>
internal sealed record RunStep(string? Binding, PlannedCommand Step)
{
    /// <summary>Whether the mutation gives what this statement gives.</summary>
    public bool IsTerminal { get; init; }
}

/// <summary>
/// Cuts the statements of a mutation into runs, each of which can travel in one batch (053): no statement of a run
/// needs a value that the database produces in it, none follows one that may give no row, one that compares a key
/// of a binding comes first in its run, and none holds statements of a block 'atomic' (070) and others. One that writes
/// collections with a table (048) is a run by itself: the rows it gives are what the statements over the items are run
/// for. So is an insert from a list (055) that returns its rows, which it may have to put in the order of the list; one
/// that counts them travels with the others.
/// </summary>
internal static class StatementRuns
{
    /// <summary>The runs, in order, with the statements binding what the caller gave where a binding held it.</summary>
    public static IReadOnlyList<IReadOnlyList<RunStep>> Of(PlannedMutation mutation)
    {
        var runs = new List<List<RunStep>>();
        var values = new CallerValues();
        var produced = new HashSet<string>(StringComparer.Ordinal);
        var mayStop = false;

        var steps = mutation
            .Preceding.Select(x => new RunStep(x.Binding, x.Step))
            .Append(new RunStep(null, mutation.Terminal) { IsTerminal = true })
            .Concat(mutation.Following.Select(x => new RunStep(x.Binding, x.Step)));

        foreach (var written in steps)
        {
            var (binding, planned) = written;
            var step = values.Replace(planned);

            // A comparison that waits for a binding comes after every statement before its own, as when each went alone.
            var compares = step.Checks.Any(x => x.WaitsForABinding);

            var isByItself =
                step.Collections.Count > 0
                || step.ReturnsRowsFromList
                || step.Kept is not null;

            var crossesBlock =
                runs.Count > 0 && step.Command.Block != BlockOf(runs[runs.Count - 1]);

            if (
                runs.Count == 0
                || crossesBlock
                || mayStop
                || compares
                || isByItself
                || Needed(step).Any(produced.Contains)
            )
            {
                runs.Add([]);
                produced.Clear();
            }

            runs[runs.Count - 1].Add(written with { Step = step });

            // What follows a binding that may give no row must not run without it.
            mayStop = isByItself || binding is not null && step.MayReturnNoRow;

            if (binding is not null)
            {
                produced.Add(binding);
                values.Learn(binding, step);
            }
        }

        return runs;
    }

    /// <summary>The block that holds the statements of a run, or null.</summary>
    public static AtomicBlock? BlockOf(IReadOnlyList<RunStep> run) => run[0].Step.Command.Block;

    /// <summary>The bindings whose values a statement takes.</summary>
    public static IEnumerable<string> Needed(PlannedCommand step) =>
        step
            .Binds.Concat(step.Kept?.Binds ?? [])
            .Concat(step.Checks.SelectMany(x => new[] { x.Claimed, x.Held }))
            .Select(x => x.Input)
            .Concat(
                step.Collections.SelectMany(x => x.Statements)
                    .SelectMany(x => x.Binds)
                    .OfType<ItemsBind>()
                    .Select(x => x.Source)
            )
            .SelectMany(BindingsOf);

    private static IEnumerable<string> BindingsOf(SqlInput input) =>
        input switch
        {
            BindingInput binding => [binding.Name],
            ElementInput element => BindingsOf(element.Value),
            MapKeyInput key => BindingsOf(key.Value),
            MapValueInput value => BindingsOf(value.Value),
            _ => [],
        };
}
