using System.Collections.Generic;
using System.Globalization;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

// 094: 'pick <n> per <key>, …' inside a query block.
internal sealed partial class UnitParser
{
    private const string PickTakesNoWhen = "'pick' takes no 'when'; it always applies";

    private static bool IsOfOrderedRows(QueryClause clause) =>
        clause is OrderClause or SkipClause or TakeClause or PickClause;

    // pick := 'pick' (integer | name) 'per' expression (',' expression)*
    private bool ParsePick(BlockBody body)
    {
        CheckClauseOrder("pick", isLate: body.Select is not null);
        body.HasSkip = false;
        body.HasTake = false;

        if (Peek().Text == "per" && PeekAt(2).Text != "per" && !_parameterNames.Contains("per"))
        {
            _pos++;

            InvalidPick(
                LocationOf(Current),
                "'pick' takes how many rows of each key it keeps before 'per', as in 'pick 1 per …'"
            );

            return false;
        }

        if (ParsePageBound(allowWhen: false) is not { } count)
        {
            return false;
        }

        ExpectAtCursor("per");

        if (!IsKeyword("per"))
        {
            RefuseWithoutPer(count);

            return false;
        }

        _pos++; // 'per'

        if (ParsePickKeys() is not { } keys)
        {
            return false;
        }

        if (IsKeyword("when"))
        {
            InvalidPick(LocationOf(Current), PickTakesNoWhen);

            return false;
        }

        body.Clauses.Add(new PickClause(count, new EquatableArray<Expression>([.. keys])));

        return true;
    }

    private void RefuseWithoutPer(PageBound count)
    {
        if (IsKeyword("when"))
        {
            InvalidPick(LocationOf(Current), PickTakesNoWhen);

            return;
        }

        var rows = Written(count);

        InvalidPick(
            count.Location,
            $"'pick {rows}' does not say of what; write 'take {rows}' for the first rows of the result, or "
                + $"'pick {rows} per …' for the first rows of each key"
        );
    }

    private List<Expression>? ParsePickKeys()
    {
        var keys = new List<Expression>();

        do
        {
            if (ParseExpression(place: new() { VariesByRow = true }) is not { } key)
            {
                return null;
            }

            keys.Add(key);
        } while (ConsumeToken(TokenKind.Comma));

        return keys;
    }

    // 'take' and 'skip' cut the result as a whole. The current token is the 'per' after one of them.
    private bool RefusePer(string clause, PageBound bound)
    {
        var per = LocationOf(Current);
        _pos++;
        var first = _pos;

        if (ParsePickKeys() is null)
        {
            return false;
        }

        var keys = TextBetween(first, _pos - 1);

        InvalidPick(
            per,
            clause == "take"
                ? $"'take' cuts the result and has no 'per'; write 'pick {Written(bound)} per {keys}' for the first rows of each key"
                : $"'skip' passes over rows of the result and has no 'per'; write 'pick … per {keys}' for the first rows of each key"
        );

        return true;
    }

    private bool RefusePickOfCommand(string mutation)
    {
        if (!IsKeyword("pick"))
        {
            return false;
        }

        ReportInvalidUpdateSelection(
            LocationOf(Current),
            $"Mutation '{mutation}': 'pick' chooses rows of a query, and an 'update' or a 'delete' does not take it"
        );

        return true;
    }

    private static string Written(PageBound bound) =>
        bound.Parameter?.Name ?? bound.Literal.ToString(CultureInfo.InvariantCulture);

    private void InvalidPick(LocationInfo location, string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidPick,
                location,
                new EquatableArray<string>([message])
            )
        );
}
