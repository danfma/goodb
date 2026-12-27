namespace Goodb.Abstractions.Querying;

/// <summary>A policy of a table for some roles (065), whose rows the database adds to those of the other policies.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Roles">The roles it is for.</param>
/// <param name="Comment">What Goodb writes on it, which says its condition.</param>
/// <param name="ReadsValues">Whether its condition reads a value of the session.</param>
public sealed record RolePolicy(
    string Name,
    IReadOnlyList<string> Roles,
    string Comment,
    bool ReadsValues
)
{
    /// <summary>The commands it is for: every one, or the one of its <c>for:</c> (069).</summary>
    public PolicyCommands Commands { get; init; } = PolicyCommands.All;
}
