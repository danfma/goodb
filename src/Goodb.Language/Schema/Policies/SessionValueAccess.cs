using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Schema.Policies;

/// <summary>A session value as generated code reads it (041).</summary>
/// <param name="Declared">The declaration.</param>
/// <param name="RecordType">The record of its module, in full.</param>
internal sealed record SessionValueAccess(SessionValueModel Declared, string RecordType)
{
    /// <summary>The property of the record that holds the value.</summary>
    public string Property => Naming.ToPascalCase(Declared.Name);

    /// <summary>What a statement binds of it.</summary>
    public SessionInput Input =>
        new(RecordType, Property, ConvertedValue.Of(Declared.CSharp, mayBeNull: false));

    /// <summary>The name of the record of a module.</summary>
    public static string RecordName(string module) => Naming.ToPascalCase(module) + "SessionValues";

    public static SessionValueAccess Of(
        ProjectSettings settings,
        string module,
        SessionValueModel declared
    ) =>
        new(
            declared,
            $"global::{settings.NamespaceOf(declared.DeclaredIn, module)}.{RecordName(module)}"
        );
}
