using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A number written in GoodbQL for a <c>Float</c> or a <c>Double</c>.</summary>
internal static class RealLiteral
{
    /// <summary>
    /// Whether the number is within the range of the type. Beyond it, the generated C# literal does not compile.
    /// </summary>
    public static bool IsInRange(string text, string dslType)
    {
        const NumberStyles style = NumberStyles.Float;
        var invariant = CultureInfo.InvariantCulture;

        // Depending on the runtime, a number too large is refused or read as an infinity.
        return dslType == "Float"
            ? float.TryParse(text, style, invariant, out var single)
                && !float.IsInfinity(single)
                && !float.IsNaN(single)
            : double.TryParse(text, style, invariant, out var real)
                && !double.IsInfinity(real)
                && !double.IsNaN(real);
    }
}
