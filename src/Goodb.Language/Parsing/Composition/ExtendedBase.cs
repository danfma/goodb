using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>One base that a declaration extends.</summary>
/// <param name="Name">Its name, through the alias it is written with.</param>
/// <param name="Location">Where the declaration names it.</param>
internal sealed record ExtendedBase(string Name, LocationInfo Location);
