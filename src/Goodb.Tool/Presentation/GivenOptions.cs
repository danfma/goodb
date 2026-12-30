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
    public string CompletedIn(string message) =>
        this == None ? message : Command().Replace(message, Completed);

    private string Completed(Match command)
    {
        var verb = command.Groups["verb"].Value;
        var takesHistory = verb is "apply" or "status" or "baseline" or "mark";

        var history =
            takesHistory && HistorySchema is not null
                ? " --history-schema " + ScriptCommand.Quoted(HistorySchema)
                : string.Empty;

        var directory = MigrationsDirectory is null
            ? string.Empty
            : " --migrations-dir " + ScriptCommand.Quoted(MigrationsDirectory);

        return $"{command.Groups["command"].Value}{history}{directory}'";
    }

    // 'script' is not among them: ScriptCommand writes it with its options already.
    [GeneratedRegex(
        "(?<command>'(?:goodb )?migration (?<verb>create|rebase|lock|apply|status|baseline|mark)(?: [^']*)?)'"
    )]
    private static partial Regex Command();
}
