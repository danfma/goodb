namespace Goodb.SourceGeneration.Emit;

/// <summary>Who sees the types that are generated (060).</summary>
internal enum TypeAccessibility
{
    /// <summary>Default: every assembly.</summary>
    Public,

    /// <summary>The assembly of the project alone.</summary>
    Internal,

    /// <summary>The project says what is neither, which is an error; the types are written as <see cref="Public"/>.</summary>
    Unrecognized,
}

/// <summary>The build property <c>GoodbAccessibility</c>.</summary>
internal static class TypeAccessibilities
{
    public const string PropertyName = "GoodbAccessibility";

    /// <summary>Parses the value of the property; unset and empty are <see cref="TypeAccessibility.Public"/>.</summary>
    public static TypeAccessibility Parse(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" or "public" => TypeAccessibility.Public,
            "internal" => TypeAccessibility.Internal,
            _ => TypeAccessibility.Unrecognized,
        };

    /// <summary>The keyword of C# that a generated type is declared with.</summary>
    public static string Keyword(this TypeAccessibility accessibility) =>
        accessibility == TypeAccessibility.Internal ? "internal" : "public";
}
