using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Sessions;

/// <summary>A value that a session of a module holds (041), as its declaration resolves.</summary>
/// <param name="Name">The name after <c>session::</c>.</param>
/// <param name="DslType">The GoodbQL value type, through every alias and scalar.</param>
/// <param name="Setting">The setting of the database that holds it.</param>
/// <param name="DeclaredIn">The file that declares it, whose folder gives the namespace of the generated record.</param>
internal sealed record SessionValueModel(
    string Name,
    string DslType,
    string Setting,
    string DeclaredIn
)
{
    /// <summary>The C# type of the user that the scalar it is declared with gives it (045), or null.</summary>
    public CSharpType? CSharp { get; init; }
}
