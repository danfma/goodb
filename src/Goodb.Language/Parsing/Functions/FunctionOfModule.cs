namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>A function of the database that a default of another module calls (072).</summary>
/// <param name="Module">The module that declares it.</param>
/// <param name="Function">Its declaration.</param>
internal sealed record FunctionOfModule(string Module, DatabaseFunction Function);
