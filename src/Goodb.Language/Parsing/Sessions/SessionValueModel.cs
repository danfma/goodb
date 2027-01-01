using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Sessions;

/// <summary>A value that a session of a module holds (041), as its declaration resolves.</summary>
/// <param name="Name">The name after <c>session.</c>.</param>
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
    /// <summary>The module that declares it, where that is another one than the module that reads it (123); else null.</summary>
    public string? Module { get; init; }

    /// <summary>The C# type of the user that the scalar it is declared with gives it (045), or null.</summary>
    public CSharpType? CSharp { get; init; }

    /// <summary>The scalar that it is declared with, with a C# type or without, or null (092).</summary>
    public string? Scalar { get; init; }

    /// <summary>Whether it is of a scalar with two bases (131), so that what reads it is not judged.</summary>
    public bool IsDisputed { get; init; }
}
