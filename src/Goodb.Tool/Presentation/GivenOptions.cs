using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Goodb.Migrations.Applying;

namespace Goodb.Tool.Presentation;

/// <summary>
/// The <c>--history-schema</c> and <c>--migrations-dir</c> of the command in use, which each command that a message
/// tells to run has to carry: copied without them it would work on another history, or other files.
/// </summary>
/// <param name="HistorySchema">As it was given, or null when it was not.</param>
/// <param name="MigrationsDirectory">As it was named, or null when it was not.</param>
internal sealed partial record GivenOptions(string? HistorySchema, string? MigrationsDirectory)
{
    public static GivenOptions None { get; } = new(null, null);

    /// <summary>The message with the options added to each quoted command that takes them.</summary>
    /// <param name="message">What is said.</param>
    /// <param name="cited">The texts in it that are not of Goodb, as the SQL of a migration, which stay as they are.</param>
    public string CompletedIn(string message, IReadOnlyList<string> cited)
    {
        if (this == None)
        {
            return message;
        }

        var spans = SpansOf(message, cited);
        var written = new StringBuilder();
        var copied = 0;
        var from = 0;
        var span = 0;

        for (
            var command = Command().Match(message);
            command.Success;
            command = Command().Match(message, from)
        )
        {
            while (span < spans.Count && spans[span].End <= command.Index)
            {
                span++;
            }

            // What begins in a cited text is not looked at, and the search goes on after it: a quote left open there
            // would take the one that opens a command of the message.
            if (span < spans.Count && spans[span].Start <= command.Index)
            {
                from = spans[span].End;
                continue;
            }

            written.Append(message, copied, command.Index - copied).Append(Completed(command));
            copied = command.Index + command.Length;
            from = copied;
        }

        return written.Append(message, copied, message.Length - copied).ToString();
    }

    private string Completed(Match command)
    {
        var verb = command.Groups["verb"].Value;
        var takesHistory = verb is "apply" or "status" or "baseline" or "mark";

        var options = ScriptCommand.Options(
            takesHistory ? HistorySchema : null,
            MigrationsDirectory
        );

        return $"{command.Groups["command"].Value}{options}'";
    }

    // Where the cited texts are, by their start. Only one that has a command in it matters, which keeps a file of
    // thousands of statements from being searched for each.
    private static List<(int Start, int End)> SpansOf(string message, IReadOnlyList<string> cited)
    {
        var spans = new List<(int Start, int End)>();

        var holding = cited
            .Where(x => x.Contains("'goodb migration ", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal);

        foreach (var text in holding)
        {
            for (
                var at = message.IndexOf(text, StringComparison.Ordinal);
                at >= 0;
                at = message.IndexOf(text, at + text.Length, StringComparison.Ordinal)
            )
            {
                spans.Add((at, at + text.Length));
            }
        }

        spans.Sort();

        return spans;
    }

    // 'script' is not among them: ScriptCommand writes it with its options already.
    [GeneratedRegex(
        "(?<command>'goodb migration (?<verb>create|rebase|lock|apply|status|baseline|mark)(?: [^']*)?)'"
    )]
    private static partial Regex Command();
}
