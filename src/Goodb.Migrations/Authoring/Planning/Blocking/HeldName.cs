using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>A name that a constraint which stays has in its database schema.</summary>
/// <param name="Schema">The database schema.</param>
/// <param name="Entity">The entity of the constraint.</param>
/// <param name="Member">A member of the constraint; none for that of a kept table.</param>
/// <param name="Name">The name.</param>
internal sealed record HeldName(
    string Schema,
    QualifiedEntityName Entity,
    string? Member,
    string Name
);
