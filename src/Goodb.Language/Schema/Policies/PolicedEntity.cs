namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>An entity whose table has a policy, as the units find it in their statements (041).</summary>
/// <param name="Table">The table as PostgreSQL statements name it.</param>
/// <param name="Binding">The binding of the entity, in full.</param>
internal sealed record PolicedEntity(string Table, string Binding);
