using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>A migration of <c>create</c> as a person leaves it who takes each suggestion for what it says.</summary>
internal static class TakenSuggestions
{
    /// <summary>
    /// The text with the statements that the comment above a <c>todo;</c> suggests in the place of it. One that
    /// suggests none waits for another, and goes.
    /// </summary>
    public static string Of(string migration)
    {
        var lines = new List<string>();

        foreach (var line in migration.Split('\n'))
        {
            if (line.Trim() != "todo")
            {
                lines.Add(line);

                continue;
            }

            var comment = lines.AsEnumerable().Reverse().TakeWhile(IsComment).Count();

            var suggested = lines[^comment..]
                .Select(x => x.Trim()[3..])
                .Where(IsStatement)
                .ToList();

            lines.RemoveRange(lines.Count - comment, comment);
            lines.AddRange(suggested);
        }

        return string.Join('\n', lines);
    }

    private static bool IsStatement(string text) =>
        text.StartsWith("alter ", StringComparison.Ordinal)
        || text.StartsWith("rename ", StringComparison.Ordinal)
        || text.StartsWith("restore ", StringComparison.Ordinal)
        || text.StartsWith("keep ", StringComparison.Ordinal)
        || text.StartsWith("drop ", StringComparison.Ordinal)
        || text.StartsWith("create ", StringComparison.Ordinal);

    private static bool IsComment(string line) =>
        line.TrimStart().StartsWith("// ", StringComparison.Ordinal);
}
