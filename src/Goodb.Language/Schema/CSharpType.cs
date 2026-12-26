using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The C# type of the user that a scalar with <c>@csharp</c> has in the generated code (045).</summary>
/// <param name="Scalar">The scalar that names it.</param>
/// <param name="Name">The type, as <c>Domain.Email</c>.</param>
/// <param name="Converter">What converts it; the type itself where none is named.</param>
/// <param name="Base">The GoodbQL type of the scalar, which is what the database holds.</param>
internal sealed record CSharpType(string Scalar, string Name, string Converter, string Base)
{
    // The C# compiler recurses over a qualified name, so it is limited as a member path is.
    private const int MostParts = Parsing.ExpressionParser.MaxPathMembers + 1;

    /// <summary>The type as generated code writes it.</summary>
    public string TypeName => "global::" + Name;

    /// <summary>The converter as generated code writes it.</summary>
    public string ConverterName => "global::" + Converter;

    /// <summary>The C# type of the value that the converter gives the database.</summary>
    public string DatabaseTypeName =>
        TypeMap.TryMap(Base, out var clrType)
            ? clrType
            : throw new System.InvalidOperationException($"No C# type for '{Base}'.");

    /// <summary>Whether another declaration of the scalar says the same.</summary>
    public bool Agrees(CSharpType other) =>
        Name == other.Name && Converter == other.Converter && Base == other.Base;

    /// <summary>Whether two values are of one type of the user with one converter, or both of none.</summary>
    public static bool AreSame(CSharpType? first, CSharpType? second) =>
        first is null ? second is null : second is not null && first.Agrees(second);

    /// <summary>Whether a text is a qualified C# name, as the type after <c>into</c> is.</summary>
    public static bool IsQualifiedName(string name)
    {
        var parts = name.Split('.');

        return parts.Length <= MostParts && System.Array.TrueForAll(parts, IsIdentifier);
    }

    private static bool IsIdentifier(string part)
    {
        if (
            part.Length == 0
            || CSharpLexicalRules.IsReservedKeyword(part)
            || !CSharpLexicalRules.IsIdentifierStartCharacter(part[0])
        )
        {
            return false;
        }

        for (var i = 1; i < part.Length; i++)
        {
            if (!CSharpLexicalRules.IsIdentifierPartCharacter(part[i]))
            {
                return false;
            }
        }

        return true;
    }
}
