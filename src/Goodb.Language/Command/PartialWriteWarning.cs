using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Command;

/// <summary>
/// Warns when a mutation writes in more than one command, not all in one <c>atomic</c> block, and they do not travel
/// together: outside a transaction, the first command stays if a later one fails (070, ORM585).
/// </summary>
internal static class PartialWriteWarning
{
    private const string MoreThanOneRoundTrip = " and cannot be sent in one round trip";

    private const string OneByOneOnSqlite = " and SQLite runs each command on its own";

    /// <summary>The warning for <paramref name="mutation"/>, or null when it cannot stay half written.</summary>
    public static DiagnosticInfo? Of(PlannedMutation mutation, bool runsOnSqliteAlone)
    {
        var writes = mutation.Statements.Where(x => Writes(x.Command)).ToList();

        if (writes.Count < 2 || AllInOneBlock(writes) || RequiresTransaction(mutation))
        {
            return null;
        }

        if (!runsOnSqliteAlone && StatementRuns.Of(mutation).Count < 2)
        {
            return null;
        }

        var first = writes[0].Command;
        var terminal = mutation.Terminal.Command;
        var reason = runsOnSqliteAlone ? OneByOneOnSqlite : MoreThanOneRoundTrip;

        return new DiagnosticInfo(
            DiagnosticDescriptors.MutationMayStayHalfWritten,
            terminal.NameLocation ?? first.RootLocation,
            new EquatableArray<string>([terminal.Name, NameOf(first), reason])
        );
    }

    private static bool AllInOneBlock(List<PlannedCommand> writes)
    {
        var block = writes[0].Command.Block;

        return block is not null && writes.All(x => x.Command.Block == block);
    }

    // A checkpoint block refuses running outside a transaction before the first statement is sent (070).
    private static bool RequiresTransaction(PlannedMutation mutation) =>
        mutation.Statements.Any(x => x.Command.Block is { Mode: AtomicMode.Checkpoint });

    private static bool Writes(CommandModel command) =>
        command.Kind is CommandKind.Insert or CommandKind.Update or CommandKind.Delete;

    private static string NameOf(CommandModel command)
    {
        var verb = command.Kind switch
        {
            CommandKind.Insert => "insert",
            CommandKind.Update => "update",
            _ => "delete",
        };

        return $"{verb} {command.RootEntity} {command.Alias}";
    }
}
