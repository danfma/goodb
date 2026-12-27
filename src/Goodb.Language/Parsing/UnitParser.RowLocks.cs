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
    // What the completion offers of a lock, made once: a build asks for none of it.
    private static readonly string[] LockStrengths =
    [
        "update",
        "no key update",
        "share",
        "key share",
    ];

    private static readonly string[] LockedNamesStart = ["of"];
    private static readonly string[] LockWaits = ["skip locked", "nowait"];
    private static readonly string[] Locks = [.. LockStrengths.Select(x => "for " + x)];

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
        ExpectRestAtCursor(LockStrengths);

        if (ParseRowLockStrength() is not var (strength, written))
        {
            return false;
        }

        if (ParseLockedNames() is not { } names || ParseRowLockWait() is not { } wait)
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
        if (TakeWords("update"))
        {
            return (RowLockStrength.Update, "for update");
        }

        if (TakeWords("no", "key", "update"))
        {
            return (RowLockStrength.NoKeyUpdate, "for no key update");
        }

        if (TakeWords("share"))
        {
            return (RowLockStrength.Share, "for share");
        }

        if (TakeWords("key", "share"))
        {
            return (RowLockStrength.KeyShare, "for key share");
        }

        InvalidRowLock(
            $"'for' takes 'update', 'no key update', 'share' or 'key share', but found '{Describe(Current)}'"
        );

        return null;
    }

    // Null after reporting a name that is missing.
    private List<NameSegment>? ParseLockedNames()
    {
        var names = new List<NameSegment>();
        ExpectRestAtCursor(LockedNamesStart);

        if (!TakeWords("of"))
        {
            return names;
        }

        do
        {
            CursorHere?.Takes(
                new ExpectedLockedRow(_cursor!.CurrentScope, [.. names.Select(x => x.Text)])
            );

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

    private RowLockWait? ParseRowLockWait()
    {
        ExpectRestAtCursor(LockWaits);

        if (TakeWords("nowait"))
        {
            return RowLockWait.NoWait;
        }

        if (!IsKeyword("skip"))
        {
            return RowLockWait.Waits;
        }

        if (TakeWords("skip", "locked"))
        {
            return RowLockWait.SkipLocked;
        }

        InvalidRowLock("'skip' of a row lock is followed by 'locked'");

        return null;
    }

    // What the rules of a lock leave of the places where one may be written (ORM491 and 492).
    private void ExpectRowLock(BlockBody body, bool isNested)
    {
        var isOverPage = body.Clauses.Exists(x => x is TakeClause) && !body.HasTake;
        var isRefused = isNested || isOverPage || body.Clauses.Exists(x => x is SkipClause);

        if (body.Select is null && body.Lock is null && !isRefused)
        {
            CursorHere?.Expects(new ExpectedRowLock(Locks));
        }
    }

    // What is left to write of each phrase whose first words stand here with the cursor after them.
    private void ExpectRestAtCursor(string[] phrases)
    {
        if (_cursor is null)
        {
            return;
        }

        foreach (var phrase in phrases)
        {
            var words = phrase.Split(' ');
            var written = words.TakeWhile((x, i) => IsWordAt(i, x)).Count();

            if (written < words.Length && IsCursor(PeekAt(written)))
            {
                _cursor.Expects(new ExpectedRowLock([string.Join(" ", words.Skip(written))]));
            }
        }
    }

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
        if (!IsKeyword("for") || Peek().Text is not ("update" or "no" or "share" or "key"))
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
}
