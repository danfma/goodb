using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>The C# record of the values of the session that a module declares (041), whichever of its files do.</summary>
/// <param name="Module">The module.</param>
/// <param name="FilePath">The file whose place the record has.</param>
internal sealed record SessionRecord(string Module, string FilePath)
{
    /// <summary>The name of the record in C#.</summary>
    public string Name => Naming.ToPascalCase(Module) + "SessionValues";

    public string NamespaceIn(ProjectSettings settings) => settings.NamespaceOf(FilePath, Module);

    /// <summary>The record of the module of a file, which every file of it says alike; null without values.</summary>
    public static SessionRecord? Of(SchemaModel schema) =>
        schema.Sessions is [var first, ..]
            ? new SessionRecord(schema.ModuleName, first.DeclaredIn)
            : null;
}
