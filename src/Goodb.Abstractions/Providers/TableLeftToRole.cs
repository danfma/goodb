using Goodb.Abstractions.Querying;

namespace Goodb.Abstractions.Providers;

/// <summary>
/// A table with a policy whose values a session does not hold, and which a role of its own may reach without them
/// (065). Only the database knows the role, so the statement is refused there.
/// </summary>
/// <param name="Table">The table.</param>
/// <param name="Refusal">What is said to a role that is not let through.</param>
public sealed record TableLeftToRole(PolicedTable Table, string Refusal)
{
    /// <summary>
    /// The one command that the role has to have a policy for, or <see cref="PolicyCommands.All"/> where the policies
    /// of the table are not told apart by command (069).
    /// </summary>
    public PolicyCommands Command { get; init; } = PolicyCommands.All;
}
