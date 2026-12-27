using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing.Expectations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The row lock of a query (059). Its words are words only where they stand in it, so none of them is reserved.
/// </summary>
internal sealed partial class UnitParser
{
    private static readonly LockPhrase<RowLockStrength>[] LockStrengths =
    [
        new("update", RowLockStrength.Update),
        new("no key update", RowLockStrength.NoKeyUpdate),
        new("share", RowLockStrength.Share),
        new("key share", RowLockStrength.KeyShare),
    ];

    private static readonly LockPhrase<RowLockWait>[] LockWaits =
    [
        new("skip locked", RowLockWait.SkipLocked),
        new("nowait", RowLockWait.NoWait),
    ];

    // lock := 'for' strength ('of' name (',' name)*)? ('skip' 'locked' | 'nowait')?
    private bool ParseRowLock(BlockBody body, bool isNested)
    {
        var keyword = Current;

        if (body.Select is not null)
        {
            InvalidRowLock("a row lock stands before 'select'");

            return false;
        }

        if (body.Lock is not null)
        {
            InvalidRowLock("a query has one row lock");

            return false;
        }

        _pos++; // 'for'
        var asked = _cursor is not null && TakesRowLock(body, isNested) ? body : null;
        ExpectRestOfLock(asked, LockStrengths);

        if (ParseRowLockStrength() is not var (strength, written))
        {
            return false;
        }

        if (ParseLockedNames(asked) is not { } names || ParseRowLockWait(asked) is not { } wait)
        {
            return false;
        }

        if (isNested)
        {
            _diagnostics.Add(
                Located(
                    DiagnosticDescriptors.MisplacedRowLock,
                    keyword,
                    "A query in parentheses locks no row; write the lock in the query around it"
                )
            );
        }

        body.Lock = new LockClause(
            strength,
            new EquatableArray<NameSegment>([.. names]),
            wait,
            written,
            LocationOf(keyword)
        );

        return true;
    }

    private (RowLockStrength Strength, string Written)? ParseRowLockStrength()
    {
        foreach (var phrase in LockStrengths)
        {
            if (TakeWords(phrase.Words))
            {
                return (phrase.Meaning, "for " + phrase.Text);
            }
        }

        var accepted = LockStrengths.Select(x => $"'{x.Text}'").ToList();
        var last = accepted[accepted.Count - 1];

        InvalidRowLock(
            $"'for' takes {string.Join(", ", accepted.Take(accepted.Count - 1))} or {last}, but found '{Describe(Current)}'"
        );

        return null;
    }

    // Null after reporting a name that is missing.
    private List<NameSegment>? ParseLockedNames(BlockBody? asked)
    {
        var names = new List<NameSegment>();

        if (asked is not null && IsAtCursor)
        {
            ExpectOfLock(asked, ["of"]);
        }

        if (!TakeWords("of"))
        {
            return names;
        }

        do
        {
            if (asked is not null)
            {
                CursorHere?.Takes(
                    new ExpectedLockedRow(_cursor!.CurrentScope, [.. names.Select(x => x.Text)])
                );
            }

            if (Current.Kind != TokenKind.Identifier)
            {
                InvalidRowLock($"'of' takes the names of rows, but found '{Describe(Current)}'");

                return null;
            }

            names.Add(new NameSegment(Current.Text, LocationOf(Current)));
            _pos++;
        } while (ConsumeToken(TokenKind.Comma));

        return names;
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

    // A lock is the last thing before 'select', so it is offered where nothing else follows.
    private void ExpectRowLock(BlockBody body, bool isNested)
    {
        var isLast =
            Peek().Kind is TokenKind.RightBrace or TokenKind.EndOfFile
            || (Peek().Text == "select" && PeekAt(2).Text != "distinct");

        if (isLast && body.Select is null && body.Lock is null && TakesRowLock(body, isNested))
        {
            ExpectOfLock(body, [.. LockStrengths.Select(x => "for " + x.Text)]);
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
        IsKeyword("select") || IsKeyword("for") || Current.Kind == TokenKind.Semicolon;

    // A command locks what it writes by itself, so a lock written after one is a mistake of its own.
    private bool RefuseRowLockOfCommand()
    {
        if (!IsKeyword("for") || LockStrengths.All(x => x.Words[0] != Peek().Text))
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
