using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

// 016 FR-025: clause words that C# (or SQL) is used to writing joined, and that are written apart here. The joined
// operators, such as 'isnull', are the expression parser's.
internal sealed partial class UnitParser
{
    private static readonly Dictionary<string, string> JoinedClauseWords = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["orderby"] = "order by",
        ["orderbydescending"] = "order by … descending",
        ["thenby"] = "order by a, b",
        ["thenbydescending"] = "order by a, b descending",
        ["onconflict"] = "on conflict",
    };

    // For the places that wait for a clause or for the end of one. Elsewhere each of these words is free to be a name.
    private void ErrorWhereClauseMayStart(string message)
    {
        if (
            Current.Kind == TokenKind.Identifier
            && JoinedClauseWords.TryGetValue(Current.Text, out var spelling)
        )
        {
            Removed($"'{Current.Text}' is not a word of the language; write '{spelling}'");
            return;
        }

        Error(message);
    }
}
