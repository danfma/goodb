using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Names;

/// <summary>Where a function is declared.</summary>
/// <param name="Name">Where the declaration names it.</param>
/// <param name="Module">Where its file names the module, or <see langword="null"/> when it names none.</param>
/// <param name="Kind">Whether the database has it (042) or it is written in GoodbQL (103).</param>
internal sealed record FunctionPlace(LocationInfo Name, LocationInfo? Module, NameKind Kind);
