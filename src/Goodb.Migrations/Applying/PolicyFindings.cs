namespace Goodb.Migrations.Applying;

/// <summary>What a database has of the policies of one table of the schema (041, 065).</summary>
/// <param name="Table">The table, as the database quotes it.</param>
internal sealed record PolicyFindings(string Table)
{
    /// <summary>The policies of its entity that the database could hold and does not, as the schema has them.</summary>
    public IReadOnlyList<LackingPolicy> Lacking { get; init; } = [];

    /// <summary>
    /// The permissive policies of the table that the schema does not have, each with the roles it is for: they widen
    /// those of the schema.
    /// </summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    /// <summary>Why the database has no way to hold the policy of its entity, or null.</summary>
    public string? Unholdable { get; init; }

    /// <summary>Whether the schema declares <c>force: true</c> and <c>relforcerowsecurity</c> is false (082).</summary>
    public bool LacksForce { get; init; }

    /// <summary>Whether <c>relforcerowsecurity</c> is true although the schema does not declare <c>force: true</c> (082).</summary>
    public bool UnexpectedForce { get; init; }
}
