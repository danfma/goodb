using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing;

// 023: 'on conflict (…) update { … } | ignore', 063: 'on conflict ignore', and what is written like it and not supported.
internal sealed partial class UnitParser
{
    private const string ManyRows =
        "an insert writes one row; many rows are written from a list of records, as 'insert Entity x from item in list { … }'";

    private sealed record MatchedByHeader(
        IReadOnlyList<string> Key,
        Expression? Condition,
        LocationInfo Location
    );

    private bool IsOnConflict() => IsKeyword("on") && Peek().Text == "conflict";

    // 'matched by member, … [where condition]' before the block of an insert (083).
    private bool ParseMatchedBy(string alias, out MatchedByHeader? matched)
    {
        matched = null;
        var location = LocationOf(Current);
        _pos++; // 'matched'
        ExpectAtCursor("by");

        if (!ExpectKeyword("by"))
        {
            return false;
        }

        var key = new List<string>();
        var written = WrittenSoFar();

        do
        {
            if (ExpectsRowMember(alias, RowMemberUse.ConflictKey, written, []))
            {
                break;
            }

            if (ParseConflictMember(alias) is not { } member)
            {
                return false;
            }

            written?.Add(member);
            key.Add(member);
        } while (ConsumeToken(TokenKind.Comma));

        var condition = default(Expression);

        if (ConsumeKeyword("where"))
        {
            var start = _pos;
            condition = ParseExpression();

            if (condition is null)
            {
                return false;
            }

            SayMembers(alias, start, _pos);
        }

        matched = new MatchedByHeader(key, condition, location);

        return true;
    }

    // 'else keep | else discard | else update { … }' after the block of an insert (083).
    private ConflictClause? ParseInsertElse(string alias, MatchedByHeader? matched)
    {
        var elseLocation = LocationOf(Current);
        _pos++; // 'else'
        CursorHere?.Expects(new ExpectedWords(["update", "discard", "keep"]));

        var action =
            ConsumeKeyword("discard") ? ConflictAction.Ignore
            : ConsumeKeyword("keep") ? ConflictAction.Keep
            : ConflictAction.Update;

        var key = matched?.Key ?? [];
        var assignments = new List<Assignment>();
        var isWhole = true;

        if (action == ConflictAction.Update)
        {
            if (!ConsumeKeyword("update"))
            {
                Error($"expected 'update', 'discard', or 'keep' but found '{Describe(Current)}'");
                return null;
            }

            var start = _pos;
            isWhole = ParseAssignmentBlock(alias, assignments, RowMemberUse.ConflictUpdate, key);

            if (RefusePreviousRow(alias, start, _pos))
            {
                return null;
            }
        }

        return new ConflictClause(
            new EquatableArray<string>([.. key]),
            action,
            new EquatableArray<Assignment>([.. assignments]),
            matched?.Location ?? elseLocation
        )
        {
            Alias = alias,
            IsForAnyKey = matched is null,
            Condition = matched?.Condition,
            LeavesAssignmentsOut = !isWhole,
        };
    }

    private void ReportMatchedByOrElse(string mutation, string message) =>
        ReportMatchedByOrElse(LocationOf(Current), mutation, message);

    private void ReportMatchedByOrElse(LocationInfo location, string mutation, string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidMatchedByOrElse,
                location,
                new EquatableArray<string>([mutation, message])
            )
        );

    // conflict := 'on' 'conflict' (target ('where' condition)?)? ('update' block | 'ignore' | 'keep')
    // target := '(' member (',' member)* ')'
    // An 'update' or 'keep' without a target is read here too, so that it is refused for what it is.
    // Returns null after reporting why the clause cannot be read.
    private ConflictClause? ParseConflict(string alias, IReadOnlyList<string> overwritten)
    {
        var location = LocationOf(Current);
        _pos += 2; // 'on' 'conflict'

        var isForAnyKey =
            IsKeyword("ignore") || IsKeyword("update") || IsKeyword("keep") || IsKeyword("where");

        if (isForAnyKey && RefuseConditionWithoutTarget())
        {
            return null;
        }

        var key = isForAnyKey ? [] : ParseConflictKey(alias, overwritten);

        if (key is null)
        {
            return null;
        }

        if (!TryParseTargetCondition(alias, out var condition))
        {
            return null;
        }

        var assignments = new List<Assignment>();
        ExpectAtCursor("update", "ignore");

        var action =
            ConsumeKeyword("ignore") ? ConflictAction.Ignore
            : ConsumeKeyword("keep") ? ConflictAction.Keep
            : ConflictAction.Update;

        var isWhole = true;

        if (
            action == ConflictAction.Update
            && !ParseConflictUpdate(alias, key, assignments, out isWhole)
        )
        {
            return null;
        }

        return RefuseCondition()
            ? null
            : new ConflictClause(
                new EquatableArray<string>([.. key]),
                action,
                new EquatableArray<Assignment>([.. assignments]),
                location
            )
            {
                Alias = alias,
                IsForAnyKey = isForAnyKey,
                Condition = condition,
                LeavesAssignmentsOut = !isWhole,
                IsLegacy = true,
            };
    }

    // The 'where' after the target, which names a partial index (063). False once what is wrong is reported.
    private bool TryParseTargetCondition(string alias, out Expression? condition)
    {
        condition = null;

        if (!ConsumeKeyword("where"))
        {
            return !RefuseCondition();
        }

        var start = _pos;
        condition = ParseExpression();

        if (condition is null)
        {
            return false;
        }

        SayMembers(alias, start, _pos);

        return true;
    }

    // What reads the condition of an index resolves no name of a unit, so its members are said here.
    private void SayMembers(string alias, int start, int end)
    {
        for (var i = start; i + 2 < end; i++)
        {
            var isMember =
                _tokens[i] is { Kind: TokenKind.Identifier } row
                && row.Text == alias
                && _tokens[i + 1].Kind == TokenKind.Dot;

            if (isMember)
            {
                _said?.Use(_tokens[i], _names);
                _said?.MemberAfter(alias, _tokens[i + 2], _names);
            }
        }
    }

    private List<string>? ParseConflictKey(string alias, IReadOnlyList<string> overwritten)
    {
        if (!Expect(TokenKind.LeftParen, "'(' to open the conflict key"))
        {
            return null;
        }

        var key = new List<string>();
        var written = WrittenSoFar();

        while (Current.Kind is not (TokenKind.RightParen or TokenKind.EndOfFile))
        {
            if (ExpectsRowMember(alias, RowMemberUse.ConflictKey, written, overwritten))
            {
                continue;
            }

            if (ParseConflictMember(alias) is not { } member)
            {
                return null;
            }

            written?.Add(member);
            key.Add(member);
            ConsumeToken(TokenKind.Comma);
        }

        return Expect(TokenKind.RightParen, "')' to close the conflict key") ? key : null;
    }

    // A member of the row, or 'reference.part' of it (040). Further steps are read too, so that the whole name is
    // refused as no key.
    private string? ParseConflictMember(string alias)
    {
        var member = ParseMemberRef(alias);
        var reference = member;
        var part = default(Token?);
        var parts = 0;

        while (member is not null && Current.Kind == TokenKind.Dot)
        {
            _pos++;

            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a member name after '.'");

                return null;
            }

            part = Current;
            parts++;
            member = PartName.Of(member, Current.Text);
            _pos++;
        }

        if (parts == 1 && reference is not null && part is { } token)
        {
            _said?.ReferencePartAfter(alias, reference, token, _names);
        }

        return member;
    }

    private bool ParseConflictUpdate(
        string alias,
        IReadOnlyList<string> key,
        List<Assignment> assignments,
        out bool isWhole
    )
    {
        isWhole = true;

        if (!ConsumeKeyword("update"))
        {
            Error($"expected 'update', 'ignore', or 'keep' but found '{Describe(Current)}'");
            return false;
        }

        if (RefuseCondition())
        {
            return false;
        }

        var start = _pos;
        isWhole = ParseAssignmentBlock(alias, assignments, RowMemberUse.ConflictUpdate, key);

        return !RefusePreviousRow(alias, start, _pos);
    }

    private bool RefuseCondition()
    {
        if (!IsKeyword("where") && !IsKeyword("when"))
        {
            return false;
        }

        Unsupported("a condition on the update of 'on conflict' is not supported");

        return true;
    }

    private bool RefuseConditionWithoutTarget()
    {
        if (!IsKeyword("where"))
        {
            return false;
        }

        Unsupported(
            "the condition of 'on conflict' says which partial index its target names, and there is no target"
        );

        return true;
    }

    // The row that 'old' would name is the one the database holds before the update.
    private bool RefusePreviousRow(string alias, int start, int end)
    {
        // Unless the mutation itself gives the name a meaning.
        var isDeclared =
            alias == "old" || _parameterNames.Contains("old") || _bindingNames.Contains("old");

        for (var i = start; i < end && !isDeclared; i++)
        {
            var isName = _tokens[i] is { Kind: TokenKind.Identifier, Text: "old" };

            if (isName && _tokens[i - 1].Kind != TokenKind.Dot)
            {
                Unsupported(
                    _tokens[i],
                    "the previous row ('old') is not available; a member of the row is its stored value"
                );

                return true;
            }
        }

        return false;
    }

    // Looks ahead over 'returning old', 'returning old.x' and 'returning { old.x }'.
    private bool RefusePreviousRowReturned(string alias)
    {
        var end = _pos + 1;

        if (Current.Kind == TokenKind.LeftBrace)
        {
            while (
                end < _tokens.Count - 1
                && _tokens[end].Kind is not (TokenKind.RightBrace or TokenKind.EndOfFile)
            )
            {
                end++;
            }
        }

        return RefusePreviousRow(alias, _pos, end);
    }

    // An insert writes one row; these are the ways one would write several.
    private bool RefuseManyRows()
    {
        var isMany =
            Current.Kind is TokenKind.LeftBracket
            || IsKeyword("in")
            || IsKeyword("from")
            || IsKeyword("values")
            || Current.Kind == TokenKind.LeftBrace
            || (Current.Kind == TokenKind.Comma && Peek().Kind == TokenKind.LeftBrace);

        if (isMany)
        {
            Unsupported(ManyRows);
        }

        return isMany;
    }

    private void Unsupported(string message) => Unsupported(Current, message);

    private void Unsupported(Token token, string message) =>
        _diagnostics.Add(Located(DiagnosticDescriptors.UnsupportedUpsert, token, message));
}
