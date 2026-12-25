using System.Globalization;
using System.Text;

namespace Goodb.SourceGeneration.Emit;

/// <summary>A short hash of a name, the same in every build, which <see cref="string.GetHashCode()"/> is not.</summary>
internal static class StableHash
{
    /// <summary>The FNV-1a hash of the UTF-8 bytes of <paramref name="text"/>, in eight hexadecimal digits.</summary>
    public static string Of(string text)
    {
        var hash = 2166136261u;

        foreach (var value in Encoding.UTF8.GetBytes(text))
        {
            hash = unchecked((hash ^ value) * 16777619u);
        }

        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }
}
