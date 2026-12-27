using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning.Blocking;

/// <summary>A name that a constraint or an index which stays has in its database schema.</summary>
/// <param name="Schema">The database schema.</param>
/// <param name="Entity">The entity that keeps it.</param>
/// <param name="Member">A member of the constraint; none for what a table that stays has.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind">What has the name.</param>
internal sealed record HeldName(
    string Schema,
    QualifiedEntityName Entity,
    string? Member,
    string Name,
    HeldKind Kind = HeldKind.Constraint
);

/// <summary>What has a name that is held.</summary>
internal enum HeldKind
{
    Constraint,
    Index,
}
