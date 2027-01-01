namespace Goodb.Abstractions.Querying;

/// <summary>A table with a policy (041) that a statement reads or writes.</summary>
/// <param name="Table">The qualified and quoted name of the table on a database with policies.</param>
/// <param name="Entity">The entity that the table holds, as <c>module.Entity</c>.</param>
/// <param name="Policy">The name of its policy.</param>
/// <param name="HoldsEverywhere">
/// Whether a database without policies has to refuse the table: <c>@policy</c>, and not <c>@postgres::policy</c>.
/// </param>
/// <param name="Values">
/// The record of the session values that its policy reads. Where it reads those of several modules, the others are in
/// <see cref="OtherValues"/>.
/// </param>
/// <param name="Comment">What Goodb writes on the policy of the database, which says its condition.</param>
public sealed record PolicedTable(
    string Table,
    string Entity,
    string Policy,
    bool HoldsEverywhere,
    Type Values,
    string Comment
)
{
    // Each alone, in the order in which they are asked about.
    private static readonly PolicyCommands[] Single =
    [
        PolicyCommands.Select,
        PolicyCommands.Insert,
        PolicyCommands.Update,
        PolicyCommands.Delete,
    ];

    /// <summary>The records of the other modules whose session values its policies read too; none for most tables.</summary>
    public IReadOnlyList<Type> OtherValues { get; init; } = [];

    /// <summary>The policies of the table for some roles, beside that of every role (065).</summary>
    public IReadOnlyList<RolePolicy> RolePolicies { get; init; } = [];

    /// <summary>
    /// The roles that may run a command on the table without its session values: those of a policy that reads none
    /// and is for that command (065, 069). For <see cref="PolicyCommands.All"/>, those of a policy for every command.
    /// </summary>
    /// <param name="command">One command, or <see cref="PolicyCommands.All"/>.</param>
    public IEnumerable<string> RolesWithoutValues(PolicyCommands command) =>
        RolePolicies
            .Where(x =>
                command != PolicyCommands.None
                && !x.ReadsValues
                && (x.Commands & command) == command
            )
            .SelectMany(x => x.Roles);

    /// <summary>
    /// What the role of a session without values is asked about for a statement that runs
    /// <paramref name="commands"/>: each of them, or all at once where no policy is for one command alone.
    /// </summary>
    /// <param name="commands">
    /// The commands that the statement runs on the table. No command, or one that is not known, is every command: without
    /// a question the statement would be let through.
    /// </param>
    public IReadOnlyList<PolicyCommands> AskedFor(PolicyCommands commands)
    {
        if (RolePolicies.All(x => x.Commands == PolicyCommands.All))
        {
            return [PolicyCommands.All];
        }

        var isKnown =
            commands != PolicyCommands.None
            && (commands & ~PolicyCommands.All) == PolicyCommands.None;

        return isKnown ? [.. Single.Where(x => (commands & x) != 0)] : Single;
    }
}
