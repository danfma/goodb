using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The row lock of a query (059). Its words are words only where they stand in it, so none of them is reserved.
/// </summary>
internal sealed partial class UnitParser
{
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

        if (!TakeWords("of"))
        {
            return names;
        }

        do
        {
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

    // Passes over the words if all of them come next.
    private bool TakeWords(params string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            var token = _tokens[System.Math.Min(_pos + i, _tokens.Count - 1)];

            if (token.Kind != TokenKind.Identifier || token.Text != words[i])
            {
                return false;
            }
        }

        _pos += words.Length;

        return true;
    }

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
