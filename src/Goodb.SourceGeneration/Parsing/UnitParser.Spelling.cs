using System;
using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

// 016 FR-025: words that C# (or SQL) is used to writing joined, and that are written apart here.
internal sealed partial class UnitParser
{
    private static readonly Dictionary<string, string> JoinedWords = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["orderby"] = "order by",
        ["orderbydescending"] = "order by … descending",
        ["thenby"] = "order by a, b",
        ["thenbydescending"] = "order by a, b descending",
        ["onconflict"] = "on conflict",
        ["notin"] = "not in",
        ["isnull"] = "is null",
        ["isnot"] = "is not",
        ["isnotnull"] = "is not null",
    };

    // Asked only where the parser cannot go on, so each of these words stays free to be a name.
    private bool RefuseJoinedWord()
    {
        if (
            Current.Kind != TokenKind.Identifier
            || !JoinedWords.TryGetValue(Current.Text, out var spelling)
        )
        {
            return false;
        }

        Removed($"'{Current.Text}' is not a word of the language; write '{spelling}'");

        return true;
    }
}
