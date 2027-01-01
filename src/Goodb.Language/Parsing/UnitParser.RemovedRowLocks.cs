using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The row lock as it was written before 121, in the words of PostgreSQL: <c>for update of a, b skip locked</c>. It is
/// read whole, so that <c>ORM105</c> writes the lines that take its place.
/// </summary>
internal sealed partial class UnitParser
{
    private const string RemovedLockWord = "for";

    private static readonly LockPhrase<RowLockPurpose>[] RemovedLockStrengths =
    [
        new("update", RowLockPurpose.Delete),
        new("no key update", RowLockPurpose.Update),
        new("share", RowLockPurpose.Read),
        new("key share", RowLockPurpose.Keep),
    ];

    private bool StartsRemovedRowLock() =>
        IsKeyword(RemovedLockWord)
        && RemovedLockStrengths.Any(x =>
            x.Words.Select((word, i) => IsWordAt(i + 1, word)).All(y => y)
        );

    // for := 'for' strength ('of' name (',' name)*)? ('skip' 'locked' | 'nowait')?
    private bool RefuseRemovedRowLock(string alias, BlockBody body, bool isNested)
    {
        var keyword = Current;

        if (IsAfterSelect(body))
        {
            return false;
        }

        if (!StartsRemovedRowLock())
        {
            InvalidRowLock(
                $"a query has no 'for'; a row lock is written as 'lock {alias} to update'"
            );

            return false;
        }

        _pos++; // 'for'
        var strength = RemovedLockStrengths.First(x => TakeWords(x.Words));
        var isNamed = IsKeyword("of");

        if (
            ParseRemovedNames(alias, keyword) is not { } names
            || ParseRowLockWait(asked: null) is not { } wait
        )
        {
            return false;
        }

        if (isNested)
        {
            RefuseLockInParentheses(keyword);

            return true;
        }

        var purpose = LockPurposes.First(x => x.Meaning == strength.Meaning);
        var locks = names.Select(x => LockOf([x], purpose, wait, keyword)).ToList();
        var of = isNamed ? " of " + string.Join(", ", names.Select(x => x.Text)) : string.Empty;

        _diagnostics.Add(
            Located(
                DiagnosticDescriptors.RemovedDeclarationSyntax,
                keyword,
                $"'{RemovedLockWord} {strength.Text}{of}{WordsOf(wait)}'",
                NewLocks(locks)
            )
        );

        body.Locks.AddRange(locks);

        return true;
    }

    // The row of 'from' where none is named. Null after reporting a name that is missing.
    private List<NameSegment>? ParseRemovedNames(string alias, Token keyword)
    {
        if (!TakeWords("of"))
        {
            return [new NameSegment(alias, LocationOf(keyword))];
        }

        var names = new List<NameSegment>();

        do
        {
            if (Current.Kind != TokenKind.Identifier || IsKeyword("select"))
            {
                InvalidRowLock(
                    $"a row lock is written as 'lock {alias} to update', with the name of a row, but found '{Describe(Current)}'"
                );

                return null;
            }

            names.Add(new NameSegment(Current.Text, LocationOf(Current)));
            _pos++;
        } while (ConsumeToken(TokenKind.Comma));

        return names;
    }

    private static string NewLocks(List<LockClause> locks)
    {
        var lines = string.Join(" and ", locks.Select(x => $"'{x.Written}{WordsOf(x.Wait)}'"));

        return locks.Count > 1 ? lines + ", each on a line of its own" : lines;
    }

    private static string WordsOf(RowLockWait wait) =>
        LockWaits.FirstOrDefault(x => x.Meaning == wait) is { } phrase
            ? " " + phrase.Text
            : string.Empty;
}
