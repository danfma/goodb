namespace Goodb.Abstractions.Querying;

/// <summary>A table with a policy (041) that a statement reads or writes.</summary>
/// <param name="Table">The qualified and quoted name of the table on a database with policies.</param>
/// <param name="Entity">The entity that the table holds, as <c>module.Entity</c>.</param>
/// <param name="Policy">The name of its policy.</param>
/// <param name="HoldsEverywhere">
/// Whether a database without policies has to refuse the table: <c>@policy</c>, and not <c>@postgres::policy</c>.
/// </param>
/// <param name="Values">The record of the session values that its policy reads.</param>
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
    /// <summary>The policies of the table for some roles, beside that of every role (065).</summary>
    public IReadOnlyList<RolePolicy> RolePolicies { get; init; } = [];

    /// <summary>
    /// The roles that may use the table without its session values: those of a policy that reads none (065).
    /// </summary>
    public IEnumerable<string> RolesWithoutValues =>
        RolePolicies.Where(x => !x.ReadsValues).SelectMany(x => x.Roles);
}
