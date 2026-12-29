using System;

namespace Goodb.SourceGeneration.Schema;

/// <summary>The hour of a literal with a time in it.</summary>
internal static class LiteralHour
{
    /// <summary>
    /// Whether the two digits at <paramref name="position"/> are <c>24</c>. .NET 11 reads such an hour as the midnight that
    /// follows, and .NET 10 refuses it: what a file says may not depend on the SDK that builds it.
    /// </summary>
    public static bool IsTwentyFour(string text, int position) =>
        string.CompareOrdinal(text, position, "24", 0, 2) == 0;
}
