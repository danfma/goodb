using System.Collections.Generic;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Whether two names are one to SQLite, which ignores the case of ASCII letters, quoted or not, and of no other.
/// </summary>
internal sealed class SqliteNameComparer : IEqualityComparer<string>
{
    public static readonly SqliteNameComparer Instance = new();

    public bool Equals(string? x, string? y) =>
        x is null || y is null
            ? ReferenceEquals(x, y)
            : string.Equals(Fold(x), Fold(y), System.StringComparison.Ordinal);

    public int GetHashCode(string obj) => Fold(obj).GetHashCode();

    /// <summary>The name with its ASCII letters in lower case: two names are one when these are equal.</summary>
    internal static string Fold(string name)
    {
        var letters = name.ToCharArray();

        for (var i = 0; i < letters.Length; i++)
        {
            if (letters[i] is >= 'A' and <= 'Z')
            {
                letters[i] = (char)(letters[i] + 32);
            }
        }

        return new string(letters);
    }
}
