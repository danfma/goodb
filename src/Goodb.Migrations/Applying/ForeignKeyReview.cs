namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the foreign key delete rules and referenced keys of the applied migrations with those in the database (084).
/// </summary>
internal sealed record ForeignKeyReview(
    IReadOnlyList<string> Mismatched,
    IReadOnlyList<string> Warnings
)
{
    public static ForeignKeyReview Empty { get; } = new([], []);

    public IReadOnlyList<string> Notes => [.. Mismatched, .. Warnings];
}
