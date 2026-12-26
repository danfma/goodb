using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.Migrations.Functions;

/// <summary>A function of the database that a module of a project declares (042), which the database has to have.</summary>
internal sealed record DeclaredFunction(string Module, DatabaseFunction Function);
