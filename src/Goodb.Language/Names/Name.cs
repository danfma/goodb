using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Names;

/// <summary>A name as it is written in a file, with what it names.</summary>
/// <param name="Location">Where it is written.</param>
/// <param name="Kind">What it is the name of.</param>
/// <param name="Declaration">
/// Where what it names is declared, which is <paramref name="Location"/> for a declaration; <see langword="null"/> for
/// what no file declares.
/// </param>
internal sealed record Name(LocationInfo Location, NameKind Kind, LocationInfo? Declaration = null);
