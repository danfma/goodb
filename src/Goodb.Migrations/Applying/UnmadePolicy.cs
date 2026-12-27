using Goodb.Migrations.Changes;

namespace Goodb.Migrations.Applying;

/// <summary>A policy that a migration says of a table that it adopts (049), and that nothing makes.</summary>
/// <param name="Position">The number of statements of the migration before the one that says it.</param>
/// <param name="Policy">The policy.</param>
/// <param name="Statements">The statements that make it.</param>
internal sealed record UnmadePolicy(
    int Position,
    AddPolicy Policy,
    IReadOnlyList<ChangeSql> Statements
)
{
    /// <summary>Why a person has to look at the table.</summary>
    public string Reason =>
        $"'adopt' takes the table as it is, so nothing here makes the policy \"{Policy.Policy.Name}\" of "
        + $"\"{Policy.Table.Schema}\".\"{Policy.Table.Name}\"";
}
