using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The row locks of a query (059, 121). Their words are words only where they stand in one, so none of them is reserved.
/// </summary>
internal sealed partial class UnitParser
{
    private const string LockWord = "lock";

    private static readonly LockPhrase<RowLockPurpose>[] LockPurposes =
    [
        new("delete", RowLockPurpose.Delete),
        new("update", RowLockPurpose.Update),
        new("read", RowLockPurpose.Read),
        new("keep", RowLockPurpose.Keep),
    ];

    private static readonly LockPhrase<RowLockWait>[] LockWaits =
    [
        new("skip locked", RowLockWait.SkipLocked),
        new("nowait", RowLockWait.NoWait),
    ];

    // lock := 'lock' name ('.' name)* 'to' ('delete' | 'update' | 'read' | 'keep') ('skip' 'locked' | 'nowait')?
    private bool ParseRowLock(BlockBody body, bool isNested)
    {
        var keyword = Current;

        if (IsAfterSelect(body))
        {
            return false;
        }

        _pos++; // 'lock'
        var asked = AskedForLock(body, isNested);

        if (
            ParseLockedRow(asked) is not { } row
            || ParseLockPurpose(asked) is not { } purpose
            || ParseRowLockWait(asked) is not { } wait
        )
        {
            return false;
        }

        if (isNested)
        {
            RefuseLockInParentheses(keyword);
        }

        body.Locks.Add(LockOf(row, purpose, wait, keyword));

        return true;
    }

    private bool IsAfterSelect(BlockBody body)
    {
        if (body.Select is null)
        {
            return false;
        }

        InvalidRowLock("a row lock stands before 'select'");

        return true;
    }

    private void RefuseLockInParentheses(Token keyword) =>
        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.MisplacedRowLock,
                keyword,
                "A query in parentheses locks no row; write the lock in the query around it"
            )
        );

    private LockClause LockOf(
        List<NameSegment> row,
        LockPhrase<RowLockPurpose> purpose,
        RowLockWait wait,
        Token keyword
    ) =>
        new(
            new EquatableArray<NameSegment>([.. row]),
            purpose.Meaning,
            wait,
            $"{LockWord} {string.Join(".", row.Select(x => x.Text))} to {purpose.Text}",
            LocationOf(keyword)
        );

    // Null after reporting what stands where the row does.
    private List<NameSegment>? ParseLockedRow(BlockBody? asked)
    {
        var row = new List<NameSegment>();
        var isConditional = false;

        do
        {
            if (asked is not null)
            {
                CursorHere?.Takes(
                    new ExpectedLockedRow(
                        _cursor!.CurrentScope,
                        [.. row],
                        [.. asked.Locks.Select(x => x.Path)],
                        [.. asked.Clauses]
                    )
                );
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                InvalidRowLock(
                    $"'lock' names a row and says what it is for, as 'lock a to update', but found '{Describe(Current)}'"
                );

                return null;
            }

            row.Add(new NameSegment(Current.Text, LocationOf(Current), isConditional));
            _pos++;
            isConditional = Current.Kind == TokenKind.QuestionDot;
        } while (ConsumeToken(TokenKind.Dot) || ConsumeToken(TokenKind.QuestionDot));

        if (row.Count - 1 <= ExpressionParser.MaxPathMembers)
        {
            return row;
        }

        InvalidRowLock(
            $"a path has at most {ExpressionParser.MaxPathMembers} references after the alias"
        );

        return null;
    }

    private LockPhrase<RowLockPurpose>? ParseLockPurpose(BlockBody? asked)
    {
        if (asked is not null && IsAtCursor)
        {
            ExpectOfLock(asked, ["to"]);
        }

        if (!TakeWords("to"))
        {
            InvalidRowLock(
                Current.Kind == TokenKind.Comma
                    ? "'lock' takes one row; write another 'lock' for the next one, on a line of its own"
                    : $"a lock says what the row is for, as 'lock a to update', but found '{Describe(Current)}'"
            );

            return null;
        }

        ExpectRestOfLock(asked, LockPurposes);

        if (LockPurposes.FirstOrDefault(x => TakeWords(x.Words)) is { } purpose)
        {
            return purpose;
        }

        InvalidRowLock(
            $"a row is locked 'to delete', 'to update', 'to read' or 'to keep', but found '{Describe(Current)}'"
        );

        return null;
    }

    private RowLockWait? ParseRowLockWait(BlockBody? asked)
    {
        ExpectRestOfLock(asked, LockWaits);

        foreach (var phrase in LockWaits)
        {
            if (TakeWords(phrase.Words))
            {
                return phrase.Meaning;
            }
        }

        if (!IsKeyword("skip"))
        {
            return RowLockWait.Waits;
        }

        InvalidRowLock("'skip' of a row lock is followed by 'locked'");

        return null;
    }

    private BlockBody? AskedForLock(BlockBody body, bool isNested) =>
        _cursor is not null && TakesRowLock(body, isNested) ? body : null;

    // The locks are the last thing before 'select', so one is offered where nothing else follows.
    private void ExpectRowLock(BlockBody body, bool isNested)
    {
        var isLast =
            Peek().Kind is TokenKind.RightBrace or TokenKind.EndOfFile
            || Peek().Text == LockWord
            || (Peek().Text == "select" && PeekAt(2).Text != "distinct");

        if (isLast && body.Select is null && TakesRowLock(body, isNested))
        {
            ExpectOfLock(body, [LockWord]);
        }
    }

    private static bool TakesRowLock(BlockBody body, bool isNested) =>
        !isNested && !RowLockRefusals.Of(body.Clauses).Any();

    // What is left to write of each phrase whose first words stand here with the cursor after them.
    private void ExpectRestOfLock<T>(BlockBody? asked, LockPhrase<T>[] phrases)
    {
        if (asked is null)
        {
            return;
        }

        foreach (var phrase in phrases)
        {
            var written = phrase.Words.TakeWhile((x, i) => IsWordAt(i, x)).Count();

            if (written < phrase.Words.Length && IsCursor(PeekAt(written)))
            {
                ExpectOfLock(asked, [string.Join(" ", phrase.Words.Skip(written))]);
            }
        }
    }

    private void ExpectOfLock(BlockBody asked, string[] words) =>
        _cursor?.Expects(new ExpectedRowLock(_cursor.CurrentScope, words, [.. asked.Clauses]));

    // Passes over the words if all of them come next.
    private bool TakeWords(params string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            if (!IsWordAt(i, words[i]))
            {
                return false;
            }
        }

        _pos += words.Length;

        return true;
    }

    private bool IsWordAt(int offset, string word) =>
        PeekAt(offset) is { Kind: TokenKind.Identifier, Text: var text } && text == word;

    private bool MayFollowRowLock() =>
        IsKeyword("select")
        || IsKeyword(LockWord)
        || IsKeyword(RemovedLockWord)
        || Current.Kind == TokenKind.Semicolon;

    // A command locks what it writes by itself, so a lock written after one is a mistake of its own.
    private bool RefuseRowLockOfCommand()
    {
        var isLock =
            (IsKeyword(LockWord) && Peek().Kind == TokenKind.Identifier) || StartsRemovedRowLock();

        if (!isLock)
        {
            return false;
        }

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.MisplacedRowLock,
                Current,
                "A command of a mutation takes no row lock; it locks the rows that it writes"
            )
        );

        return true;
    }

    private void InvalidRowLock(string problem) =>
        _diagnostics.Add(Located(DiagnosticDescriptors.InvalidRowLock, Current, problem));

    /// <summary>Words of a row lock that are written together.</summary>
    /// <param name="text">The words, with a space between them.</param>
    /// <param name="meaning">What they say.</param>
    private sealed class LockPhrase<T>(string text, T meaning)
    {
        public string Text => text;

        public T Meaning => meaning;

        public string[] Words { get; } = text.Split(' ');
    }
}
