using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Names;

/// <summary>Where a function of the database is declared.</summary>
/// <param name="Name">Where the declaration names it.</param>
/// <param name="Module">Where its file names the module, or <see langword="null"/> when it names none.</param>
internal sealed record FunctionPlace(LocationInfo Name, LocationInfo? Module);
