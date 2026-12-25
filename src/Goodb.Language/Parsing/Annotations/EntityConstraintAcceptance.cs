using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>
/// Whether the members of an entity take what a constraint about them says, given the entities of the file. As
/// <see cref="ConstraintAcceptance"/>, it is for the schema to say.
/// </summary>
internal delegate bool EntityConstraintAcceptance(
    ConstraintModel constraint,
    EntityModel entity,
    IReadOnlyList<EntityModel> entities
);
