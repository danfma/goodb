namespace Goodb.SourceGeneration.Diagnostics;

/// <summary>The lines and columns from one place of a file to another.</summary>
internal readonly record struct LinePositionSpan(LinePosition Start, LinePosition End);
