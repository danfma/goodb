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
        // SQLite is sent no 'refresh' (099), so none can fail there.
        var writes = mutation.Statements.Where(x => !runsOnSqliteAlone || !x.IsRefresh).ToList();

        if (writes.Count < 2 || AllInOneBlock(writes) || mutation.RequiresTransaction)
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

    private static string NameOf(CommandModel command)
    {
        if (command.Call is { } call)
        {
            return $"{call.Written}(…)";
        }

        var verb = command.Kind switch
        {
            CommandKind.Insert => "insert",
            CommandKind.Update => "update",
            CommandKind.Refresh => "refresh",
            _ => "delete",
        };

        // A 'refresh' names no row.
        return $"{verb} {command.RootEntity} {command.Alias}".TrimEnd();
    }
}
