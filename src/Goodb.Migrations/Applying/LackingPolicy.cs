namespace Goodb.Migrations.Applying;

/// <summary>A policy of the schema that a table is not known to have.</summary>
/// <param name="Name">Its name.</param>
internal sealed record LackingPolicy(string Name)
{
    /// <summary>
    /// The statement that would make the policy of that name on the table the one of the schema, where only the comment of
    /// Goodb is missing from it, or null. Nobody has compared the conditions of the two: PostgreSQL writes one back in words
    /// of its own.
    /// </summary>
    public string? CommentToWrite { get; init; }
}
