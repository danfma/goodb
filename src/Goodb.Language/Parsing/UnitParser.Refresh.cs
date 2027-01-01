using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

// 099: 'refresh' of a materialized view, a command of a mutation that gives nothing.
internal sealed partial class UnitParser
{
    private const string RefreshWord = "refresh";

    private const string ConcurrentlyWord = "concurrently";

    // refresh := 'refresh' View ['concurrently']. Both words are names everywhere else.
    private CommandModel? ParseRefresh(string name, List<QueryParameter> parameters)
    {
        if (_isOfAMigration)
        {
            Unsupported(
                "'refresh' is not written in a migration, which makes a materialized view with its rows"
            );

            return null;
        }

        _pos++; // 'refresh'

        CursorHere?.Takes(
            new ExpectedSource(_cursor!.CurrentScope, IsNested: false) { IsRefreshed = true }
        );

        if (Current.Kind != TokenKind.Identifier)
        {
            Error("expected the name of a materialized view after 'refresh'");

            return null;
        }

        var root = EntityNamed(TypeNameHere());
        _pos++;
        ExpectAtCursor(ConcurrentlyWord);
        var concurrently = IsKeyword(ConcurrentlyWord) ? LocationOf(Current) : null;

        if (concurrently is not null)
        {
            _pos++;
        }

        return new CommandModel(
            name,
            CommandKind.Refresh,
            root.Text,
            Alias: string.Empty,
            new EquatableArray<QueryParameter>([.. parameters]),
            new EquatableArray<Assignment>([]),
            new EquatableArray<WhereClause>([])
        )
        {
            Concurrently = concurrently,
            RootLocation = root.Location,
            RootAliasName = root.AliasName,
        };
    }

    // The name that holds what the last command before one or more 'refresh' gives, or null.
    private static string? HeldBeforeARefresh(List<PrecedingCommand> commands)
    {
        var last = commands.FindLastIndex(x => x.Command.Kind != CommandKind.Refresh);

        return last >= 0 && last < commands.Count - 1 ? commands[last].Binding : null;
    }

    private void RefuseBoundRefresh(CommandModel refresh, string binding) =>
        RefuseRefresh(
            refresh,
            $"'refresh {refresh.RootEntity}' gives nothing that '{binding}' could hold; write it without 'with'"
        );

    private void RefuseRefresh(CommandModel refresh, string problem) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidRefresh,
                refresh.RootLocation,
                new EquatableArray<string>([problem])
            )
        );
}
