using System.Collections.Generic;
using System.Linq;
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

    // A member of the row that 'matched by' names, or a part of a reference of it.
    private sealed record ConflictMember(
        string Column,
        EquatableArray<string> PartPath,
        LocationInfo ColumnLocation,
        LocationInfo? PartLocation
    )
    {
        public string Name => PartPath.Aggregate(Column, PartName.Of);
    }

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
        var overwritten = _cursor is null ? null : OverwrittenAhead(alias);

        do
        {
            if (ExpectsRowMember(alias, RowMemberUse.ConflictKey, written, overwritten))
            {
                continue;
            }

            if (ParseConflictMember(alias) is not { } member)
            {
                return false;
            }

            written?.Add(member.Name);
            key.Add(member.Name);
        } while (ConsumeToken(TokenKind.Comma));

        var condition = default(Expression);
        ExpectAtCursor("where");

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

    // 'update Entity alias matched by member == value, … [where condition] { … } else insert [same [except …]] [{ … }]'
    // Lowers directly into the insert-side CommandModel + ConflictClause so both sides emit one INSERT ... ON CONFLICT DO UPDATE (083 FR-020).
    private bool ParseUpdateMatchedBy(
        string mutation,
        string alias,
        List<Assignment> insertAssignments,
        out bool isWhole,
        out ConflictClause? conflict
    )
    {
        isWhole = true;
        conflict = null;

        var matchedLocation = LocationOf(Current);
        _pos++; // 'matched'
        ExpectAtCursor("by");

        if (!ExpectKeyword("by"))
        {
            return false;
        }

        var matchedKey = new List<string>();
        var matchedByAssignments = new List<Assignment>();
        var written = WrittenSoFar();

        do
        {
            if (ExpectsRowMember(alias, RowMemberUse.ConflictKey, written, []))
            {
                continue;
            }

            if (ParseConflictMember(alias) is not { } member)
            {
                return false;
            }

            if (Current.Kind != TokenKind.EqualEqual)
            {
                ReportMatchedByOrElse(
                    mutation,
                    "in 'update … matched by', each key member must be compared with '==' alone"
                );

                return false;
            }

            var opLocation = LocationOf(Current);
            _pos++; // '=='

            var value = ParseValue(
                assignedNull: null,
                new AssignedMember(alias, member.Column) { PartPath = member.PartPath }
            );

            if (value is null)
            {
                return false;
            }

            written?.Add(member.Name);
            matchedKey.Add(member.Name);

            matchedByAssignments.Add(
                new Assignment(member.Column, value, AssignmentOperator.Replace, opLocation)
                {
                    ColumnLocation = member.ColumnLocation,
                    PartPath = member.PartPath,
                    PartLocation = member.PartLocation,
                    IsMatchedBy = true,
                }
            );
        } while (ConsumeToken(TokenKind.Comma));

        var indexCondition = default(Expression);
        ExpectAtCursor("where");

        if (ConsumeKeyword("where"))
        {
            var start = _pos;
            indexCondition = ParseExpression();

            if (indexCondition is null)
            {
                return false;
            }

            SayMembers(alias, start, _pos);
        }

        if (IsKeyword("order") || IsKeyword("take") || IsKeyword("skip"))
        {
            Report(LocationOf(Current), DiagnosticDescriptors.UpdateTakeWithMatchedBy, mutation);

            return false;
        }

        if (IsKeyword("if"))
        {
            ReportInvalidConditionalConflict(
                mutation,
                "'update … matched by' takes no 'if'; write a condition from the 'insert' side"
            );

            return false;
        }

        if (IsKeyword("set"))
        {
            ReportMatchedByOrElse(
                mutation,
                "write '{ … }' directly after 'matched by', without 'set'"
            );

            return false;
        }

        var updateAssignments = new List<Assignment>();
        var updateStart = _pos;

        var updateWhole = ParseAssignmentBlock(
            alias,
            updateAssignments,
            RowMemberUse.ConflictUpdate,
            matchedKey
        );

        if (RefusePreviousRow(alias, updateStart, _pos))
        {
            return false;
        }

        ExpectAtCursor("else");

        if (!IsKeyword("else"))
        {
            if (!IsCutShortAfterBlock(updateWhole))
            {
                ReportMatchedByOrElse(
                    matchedLocation,
                    mutation,
                    "'update … matched by' requires 'else insert'"
                );
            }

            return false;
        }

        _pos++; // 'else'
        ExpectAtCursor("insert");

        if (IsKeyword("keep") || IsKeyword("discard"))
        {
            ReportInvalidConditionalConflict(
                mutation,
                $"'update … matched by' takes 'else insert', not 'else {Current.Text}'"
            );

            return false;
        }

        if (!ConsumeKeyword("insert"))
        {
            ReportMatchedByOrElse(mutation, "'update … matched by' requires 'else insert'");

            return false;
        }

        ExpectAtCursor("same");
        var copiesAssignments = ConsumeKeyword("same");
        var except = new List<ExceptedMember>();

        if (copiesAssignments)
        {
            ExpectAtCursor("except");

            if (ConsumeKeyword("except") && !ParseExceptMembers(alias, matchedKey, except))
            {
                return false;
            }
        }
        else if (IsKeyword("except"))
        {
            ReportMatchedByOrElse(mutation, "'except' stands only after 'same'");

            return false;
        }

        if (IsKeyword("if"))
        {
            ReportInvalidConditionalConflict(
                mutation,
                "'else insert' takes no 'if'; write a condition from the 'insert' side"
            );

            return false;
        }

        var insertBlockAssignments = new List<Assignment>();
        var hasInsertBlock = false;
        var insertWhole = true;

        if (Current.Kind == TokenKind.LeftBrace)
        {
            hasInsertBlock = true;
            var insertStart = _pos;

            insertWhole = ParseAssignmentBlock(
                alias,
                insertBlockAssignments,
                RowMemberUse.Insert,
                matchedKey
            );

            if (RefusePreviousRow(alias, insertStart, _pos))
            {
                return false;
            }
        }
        else if (!copiesAssignments && !CanEndElseUpdate())
        {
            Error($"expected '{{' or 'same' after 'else insert' but found '{Describe(Current)}'");

            return false;
        }

        if (IsKeyword("else") || IsKeyword("if"))
        {
            ReportInvalidConditionalConflict(
                mutation,
                $"'{Current.Text}' has no meaning after 'else insert'"
            );

            return false;
        }

        insertAssignments.AddRange(matchedByAssignments);
        insertAssignments.AddRange(insertBlockAssignments);
        isWhole = insertWhole;

        conflict = new ConflictClause(
            new EquatableArray<string>([.. matchedKey]),
            ConflictAction.Update,
            new EquatableArray<Assignment>([.. updateAssignments]),
            matchedLocation
        )
        {
            Alias = alias,
            IsForAnyKey = false,
            Condition = indexCondition,
            CopiesAssignments = copiesAssignments,
            Except = new EquatableArray<ExceptedMember>([.. except]),
            HasBlock = hasInsertBlock,
            IsFromUpdate = true,
            MatchedByAssignmentCount = matchedByAssignments.Count,
            LeavesAssignmentsOut = !updateWhole,
        };

        return true;
    }

    // Looks ahead from 'matched by' to the insert block for 'overwrite alias.member', or null when no block exists yet.
    private List<string>? OverwrittenAhead(string alias)
    {
        var i = _pos;

        while (i < _tokens.Count && _tokens[i].Kind != TokenKind.EndOfFile)
        {
            if (_tokens[i].Kind == TokenKind.LeftBrace)
            {
                break;
            }

            if (_tokens[i].Kind is TokenKind.RightBrace or TokenKind.Semicolon)
            {
                return null;
            }

            i++;
        }

        if (i >= _tokens.Count || _tokens[i].Kind != TokenKind.LeftBrace)
        {
            return null;
        }

        var overwritten = new List<string>();
        var depth = 0;

        for (; i < _tokens.Count && _tokens[i].Kind != TokenKind.EndOfFile; i++)
        {
            if (_tokens[i].Kind == TokenKind.LeftBrace)
            {
                depth++;
                continue;
            }

            if (_tokens[i].Kind == TokenKind.RightBrace)
            {
                depth--;

                if (depth == 0)
                {
                    break;
                }

                continue;
            }

            if (
                depth == 1
                && _tokens[i] is { Kind: TokenKind.Identifier, Text: "overwrite" }
                && i + 3 < _tokens.Count
                && _tokens[i + 1] is { Kind: TokenKind.Identifier } row
                && row.Text == alias
                && _tokens[i + 2].Kind == TokenKind.Dot
                && _tokens[i + 3] is { Kind: TokenKind.Identifier } member
            )
            {
                overwritten.Add(member.Text);
            }
        }

        return overwritten;
    }

    // 'else keep | else discard | else update [same [except member, …]] [if condition] [{ … }] [else keep | else discard]'
    // after the block of an insert (083).
    private ConflictClause? ParseInsertElse(string mutation, string alias, MatchedByHeader? matched)
    {
        var elseLocation = LocationOf(Current);
        _pos++; // 'else'

        CursorHere?.Expects(
            new ExpectedWords(matched is null ? ["discard"] : ["update", "discard", "keep"])
        );

        var action =
            ConsumeKeyword("discard") ? ConflictAction.Ignore
            : ConsumeKeyword("keep") ? ConflictAction.Keep
            : ConflictAction.Update;

        var key = matched?.Key ?? [];
        var assignments = new List<Assignment>();
        var except = new List<ExceptedMember>();
        var copiesAssignments = false;
        var hasBlock = false;
        var isWhole = true;
        var updateCondition = default(Expression);
        var updateConditionLocation = default(LocationInfo);
        var fallback = ConflictFallback.Discard;

        if (action != ConflictAction.Update)
        {
            if (IsKeyword("if") || IsKeyword("else"))
            {
                ReportInvalidConditionalConflict(
                    mutation,
                    $"'{Current.Text}' has no meaning after 'else {(action == ConflictAction.Keep ? "keep" : "discard")}'"
                );

                return null;
            }
        }
        else
        {
            if (!ConsumeKeyword("update"))
            {
                Error($"expected 'update', 'discard', or 'keep' but found '{Describe(Current)}'");
                return null;
            }

            CursorHere?.Expects(new ExpectedWords(["same", "if"]));
            copiesAssignments = ConsumeKeyword("same");

            if (copiesAssignments)
            {
                CursorHere?.Expects(new ExpectedWords(["except", "if"]));

                if (ConsumeKeyword("except") && !ParseExceptMembers(alias, key, except))
                {
                    return null;
                }
            }
            else if (IsKeyword("except"))
            {
                ReportMatchedByOrElse(mutation, "'except' stands only after 'same'");
                return null;
            }

            ExpectAtCursor("if");

            if (IsKeyword("where"))
            {
                ReportMatchedByOrElse(
                    mutation,
                    "write 'if' for a condition on 'else update', not 'where'"
                );

                return null;
            }

            if (IsKeyword("if"))
            {
                updateConditionLocation = LocationOf(Current);
                _pos++; // 'if'
                var condStart = _pos;

                updateCondition = ParseExpression(
                    nestedQueryRefusal: new NestedQueryRefusal(
                        DiagnosticDescriptors.UnsupportedUpsert,
                        $"Mutation '{mutation}': 'if' in 'else update' cannot contain a subquery",
                        $"Mutation '{mutation}': 'if' in 'else update' cannot contain an aggregate"
                    )
                );

                if (updateCondition is null || RefusePreviousRow(alias, condStart, _pos))
                {
                    return null;
                }
            }

            if (Current.Kind == TokenKind.LeftBrace)
            {
                hasBlock = true;
                var start = _pos;

                isWhole = ParseAssignmentBlock(
                    alias,
                    assignments,
                    RowMemberUse.ConflictUpdate,
                    key
                );

                if (RefusePreviousRow(alias, start, _pos))
                {
                    return null;
                }
            }
            else if (!copiesAssignments && !CanEndElseUpdate())
            {
                Error(
                    $"expected '{{', 'same', or 'if' after 'else update' but found '{Describe(Current)}'"
                );

                return null;
            }

            if (IsKeyword("if"))
            {
                ReportMatchedByOrElse(
                    mutation,
                    updateCondition is null
                        ? "'if' comes before the '{ … }' block of 'else update'"
                        : "only one 'if' stands on 'else update'"
                );

                return null;
            }

            if (updateCondition is not null)
            {
                ExpectAtCursor("else");
            }

            if (IsKeyword("else"))
            {
                if (updateCondition is null)
                {
                    ReportInvalidConditionalConflict(
                        mutation,
                        "a second 'else' has no meaning without 'if'"
                    );

                    return null;
                }

                _pos++; // 'else'
                CursorHere?.Expects(new ExpectedWords(["keep", "discard"]));

                if (ConsumeKeyword("keep"))
                {
                    fallback = ConflictFallback.Keep;
                }
                else if (ConsumeKeyword("discard"))
                {
                    fallback = ConflictFallback.Discard;
                }
                else
                {
                    ReportInvalidConditionalConflict(
                        mutation,
                        "after 'if', 'else' takes 'keep' or 'discard'"
                    );

                    return null;
                }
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
            UpdateCondition = updateCondition,
            UpdateConditionLocation = updateConditionLocation,
            Fallback = fallback,
            CopiesAssignments = copiesAssignments,
            Except = new EquatableArray<ExceptedMember>([.. except]),
            HasBlock = hasBlock,
            LeavesAssignmentsOut = !isWhole,
        };
    }

    private void ReportInvalidConditionalConflict(string mutation, string message) =>
        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.InvalidConditionalConflict,
                LocationOf(Current),
                new EquatableArray<string>([mutation, message])
            )
        );

    private bool ParseExceptMembers(
        string alias,
        IReadOnlyList<string> key,
        List<ExceptedMember> except
    )
    {
        var written = WrittenSoFar();

        do
        {
            if (ExpectsRowMember(alias, RowMemberUse.ConflictUpdate, written, key: key))
            {
                continue;
            }

            var location = LocationOf(Current);

            if (ParseMemberRef(alias) is not { } member)
            {
                return false;
            }

            written?.Add(member);
            except.Add(new ExceptedMember(member, location));
        } while (ConsumeToken(TokenKind.Comma));

        return true;
    }

    // Whether the text ends in or right after a block with an error, which was said already: its 'else' may follow.
    private bool IsCutShortAfterBlock(bool isWhole) =>
        !isWhole && Current.Kind == TokenKind.EndOfFile;

    private bool CanEndElseUpdate() =>
        Current.Kind is TokenKind.RightBrace or TokenKind.RightParen or TokenKind.Semicolon
        || IsKeyword("returning")
        || IsKeyword("else")
        || IsKeyword("if");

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

    // 083 FR-025: 'on conflict' was removed; reports ORM105 showing the new form and skips the old clause cleanly.
    private void ReportRemovedOnConflict()
    {
        var location = LocationOf(Current);
        _pos += 2; // 'on' 'conflict'

        var target = default(string);

        if (Current.Kind == TokenKind.LeftParen)
        {
            var start = Current.Start + Current.Length;
            var depth = 1;
            _pos++;

            while (_pos < _tokens.Count && depth > 0 && Current.Kind != TokenKind.EndOfFile)
            {
                if (Current.Kind == TokenKind.LeftParen)
                {
                    depth++;
                }
                else if (Current.Kind == TokenKind.RightParen)
                {
                    depth--;

                    if (depth == 0)
                    {
                        target = _source[start..Current.Start].Trim();
                        _pos++;
                        break;
                    }
                }

                _pos++;
            }
        }

        var condition = default(string);

        if (IsKeyword("where"))
        {
            var start = Current.Start;
            var end = Current.Start + Current.Length;
            _pos++;
            var depth = 0;

            while (_pos < _tokens.Count && Current.Kind != TokenKind.EndOfFile)
            {
                if (Current.Kind is TokenKind.LeftParen or TokenKind.LeftBracket)
                {
                    depth++;
                }
                else if (Current.Kind is TokenKind.RightParen or TokenKind.RightBracket)
                {
                    depth--;
                }
                else if (
                    depth == 0
                    && Current.Kind == TokenKind.Identifier
                    && Current.Text is "ignore" or "keep" or "update"
                    && (_pos == 0 || _tokens[_pos - 1].Kind != TokenKind.Dot)
                )
                {
                    break;
                }
                else if (
                    depth == 0
                    && Current.Kind
                        is TokenKind.RightBrace
                            or TokenKind.Semicolon
                            or TokenKind.LeftBrace
                )
                {
                    break;
                }

                end = Current.Start + Current.Length;
                _pos++;
            }

            condition = _source[start..end].Trim();
        }

        var action =
            ConsumeKeyword("ignore") ? "else discard"
            : ConsumeKeyword("keep") ? "else keep"
            : ConsumeKeyword("update") ? "else update { … }"
            : null;

        if (action == "else update { … }" && Current.Kind == TokenKind.LeftBrace)
        {
            SkipBalancedBraces();
        }

        var (removed, replacement) = RemovedOnConflictText(target, condition, action);

        _diagnostics.Add(
            new DiagnosticInfo(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                location,
                new EquatableArray<string>([removed, replacement])
            )
        );
    }

    private static (string Removed, string Replacement) RemovedOnConflictText(
        string? target,
        string? condition,
        string? action
    )
    {
        if (target is null && condition is null && action == "else discard")
        {
            return ("'on conflict ignore'", "'else discard'");
        }

        var matched =
            target is null ? "matched by …"
            : condition is null ? $"matched by {target}"
            : $"matched by {target} {condition}";

        var tail = action ?? "'else discard', 'else keep', or 'else update { … }'";

        return action is null
            ? ("'on conflict'", $"'{matched}' before the block and {tail} after it")
            : ("'on conflict'", $"'{matched}' before the block and '{tail}' after it");
    }

    private void SkipBalancedBraces()
    {
        var depth = 0;

        while (_pos < _tokens.Count && Current.Kind != TokenKind.EndOfFile)
        {
            if (Current.Kind == TokenKind.LeftBrace)
            {
                depth++;
            }
            else if (Current.Kind == TokenKind.RightBrace)
            {
                depth--;
                _pos++;

                if (depth <= 0)
                {
                    break;
                }

                continue;
            }

            _pos++;
        }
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

    // A member of the row, or 'reference.part' of it (040). Further steps are read too, so that the whole name is
    // refused as no key.
    private ConflictMember? ParseConflictMember(string alias)
    {
        if (ParseMemberRef(alias) is not { } column)
        {
            return null;
        }

        var columnLocation = LocationOf(_tokens[_pos - 1]);
        var parts = new List<Token>();

        while (Current.Kind == TokenKind.Dot)
        {
            _pos++;

            if (Current.Kind != TokenKind.Identifier)
            {
                Error("expected a member name after '.'");

                return null;
            }

            parts.Add(Current);
            _pos++;
        }

        if (parts.Count == 1)
        {
            _said?.ReferencePartAfter(alias, column, parts[0], _names);
        }

        return new ConflictMember(
            column,
            new EquatableArray<string>([.. parts.Select(x => x.Text)]),
            columnLocation,
            parts.Count > 0 ? LocationOf(parts[0]) : null
        );
    }

    // The row that 'old' would name is the one the database holds before the update.
    private bool RefusePreviousRow(string alias, int start, int end, bool allowResultName = false)
    {
        // Unless the mutation itself gives the name a meaning.
        var isDeclared =
            alias == "old" || _parameterNames.Contains("old") || _bindingNames.Contains("old");

        for (var i = start; i < end && !isDeclared; i++)
        {
            var isName = _tokens[i] is { Kind: TokenKind.Identifier, Text: "old" };

            if (
                isName
                && _tokens[i - 1].Kind != TokenKind.Dot
                && !(
                    allowResultName
                    && i + 1 < _tokens.Count
                    && _tokens[i + 1].Kind == TokenKind.Equals
                )
            )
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

        return RefusePreviousRow(
            alias,
            _pos,
            end,
            allowResultName: Current.Kind == TokenKind.LeftBrace
        );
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
