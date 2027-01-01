using Goodb.Migrations.Applying;

namespace Goodb.Migrations.Recording;

/// <summary>What the comparison of the history with the files gave.</summary>
/// <param name="Refusal">What no acceptance makes up for, or null.</param>
/// <param name="Differing">The migrations with other SQL, in the order of the history.</param>
internal sealed record SqlComparison(
    MigrationRefusal? Refusal,
    IReadOnlyList<DifferingSql> Differing
)
{
    public static SqlComparison Refused(MigrationRefusal refusal) => new(refusal, []);
}
