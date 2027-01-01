using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing;

// 110: the call of a function that gives nothing, a command of a mutation.
internal sealed partial class UnitParser
{
    // call := [module '.'] name '(' arguments ')'. No clause is a name of a function, so 'where (' starts none.
    private bool IsCallHere() =>
        Current.Kind == TokenKind.Identifier
        && !ClauseWords.Contains(Current.Text)
        && (Peek().Kind == TokenKind.LeftParen || IsQualifiedCallHere());

    private bool IsQualifiedCallHere() =>
        Peek().Kind is TokenKind.Dot or TokenKind.DoubleColon
        && PeekAt(2).Kind == TokenKind.Identifier
        && PeekAt(3).Kind == TokenKind.LeftParen;

    private CommandModel? ParseCall(string name, List<QueryParameter> parameters)
    {
        var from = Current;
        var saidBefore = _diagnostics.Count;
        var parser = NewExpressionParser();
        var call = parser.ParseCall();
        _pos = parser.Position;

        if (call is null)
        {
            if (_diagnostics.Count == saidBefore)
            {
                _diagnostics.Add(
                    Located(
                        DiagnosticDescriptors.SyntaxError,
                        from,
                        $"expected a command of the mutation, or the call of a function, but found '{Describe(from)}'"
                    )
                );
            }

            return null;
        }

        return new CommandModel(
            name,
            CommandKind.Call,
            RootEntity: string.Empty,
            Alias: string.Empty,
            new EquatableArray<QueryParameter>([.. parameters]),
            new EquatableArray<Assignment>([]),
            new EquatableArray<WhereClause>([])
        )
        {
            Call = call,
            RootLocation = call.Location,
        };
    }

    // Of a function that is known to be one, so that a clause that is written wrong is told as such.
    private bool RefuseCallOfQuery()
    {
        if (!IsCallHere() || !NamesAFunction())
        {
            return false;
        }

        var called =
            Peek().Kind == TokenKind.LeftParen
                ? Current.Text
                : $"{Current.Text}.{PeekAt(2).Text}";

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.FunctionNotCalledHere,
                Current,
                called,
                "a query",
                ReasonsOfNoCall.QueryOnlyReads
            )
        );

        return true;
    }

    private bool NamesAFunction() =>
        Peek().Kind == TokenKind.LeftParen
            ? _moduleNames.Functions.Contains(Current.Text)
            : _qualifications.IsModule(Current.Text);
}
