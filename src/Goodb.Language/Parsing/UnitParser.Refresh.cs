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

    // A 'refresh' gives nothing, so the mutation gives what its last other command does, and the ones after it follow.
    // Null after reporting that nothing but a 'with' stands before them, which only binds a value for a command.
    private CommandModel? ResultOf(MutationBody body)
    {
        var last = body.Commands.FindLastIndex(x => x.Command.Kind != CommandKind.Refresh);
        var terminal = last < 0 ? body.Commands.Count - 1 : last;

        if (body.Commands[terminal].Binding is { } binding)
        {
            RefuseRefresh(
                body.Commands[^1].Command,
                $"nothing uses '{binding}': a 'refresh' takes no value, so write a command that does, or the one of '{binding}' without 'with'"
            );

            return null;
        }

        return body.Commands[terminal].Command with
        {
            Preceding = new EquatableArray<PrecedingCommand>([.. body.Commands.Take(terminal)]),
            Following = new EquatableArray<CommandModel>([
                .. body.Commands.Skip(terminal + 1).Select(x => x.Command),
            ]),
        };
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
