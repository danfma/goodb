using System;
using System.Collections.Generic;
using System.Linq;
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
    public string CompletedIn(string message, IEnumerable<string> cited) =>
        this == None
            ? message
            : CompletedAround(message, [.. cited.OrderByDescending(x => x.Length)]);

    // Longest first, so that a statement that holds another one is kept whole.
    private string CompletedAround(string message, ReadOnlySpan<string> cited)
    {
        if (cited.IsEmpty)
        {
            return Command().Replace(message, Completed);
        }

        var parts = message.Split(cited[0]);

        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = CompletedAround(parts[i], cited[1..]);
        }

        return string.Join(cited[0], parts);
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

    // 'script' is not among them: ScriptCommand writes it with its options already.
    [GeneratedRegex(
        "(?<command>'goodb migration (?<verb>create|rebase|lock|apply|status|baseline|mark)(?: [^']*)?)'"
    )]
    private static partial Regex Command();
}
