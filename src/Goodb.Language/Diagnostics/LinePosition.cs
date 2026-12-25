namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>A place in a file by its line and its column, both from zero.</summary>
internal readonly record struct LinePosition(int Line, int Character);
