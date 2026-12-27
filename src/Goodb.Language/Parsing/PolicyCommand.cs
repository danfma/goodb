namespace Goodb.SourceGeneration.Parsing;

/// <summary>The one command that the policy of a role may be for (069).</summary>
internal enum PolicyCommand
{
    Select,
    Insert,
    Update,
    Delete,
}

/// <summary>The words that <c>for:</c> takes, which are in lower case.</summary>
internal static class PolicyCommandWords
{
    public static IReadOnlyList<PolicyCommand> All { get; } =
    [PolicyCommand.Select, PolicyCommand.Insert, PolicyCommand.Update, PolicyCommand.Delete];

    /// <summary>The words as a sentence lists them.</summary>
    public static string Listed => string.Join(", ", All.Select(x => $"\"{WordOf(x)}\""));

    public static string WordOf(PolicyCommand command) =>
        command switch
        {
            PolicyCommand.Select => "select",
            PolicyCommand.Insert => "insert",
            PolicyCommand.Update => "update",
            PolicyCommand.Delete => "delete",
            _ => throw new System.ArgumentOutOfRangeException(nameof(command)),
        };

    /// <summary>The command that the word names, or null.</summary>
    public static PolicyCommand? Named(string word) =>
        All.Where(x => WordOf(x) == word).Select(x => (PolicyCommand?)x).FirstOrDefault();
}
