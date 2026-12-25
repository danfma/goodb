using System.Globalization;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A number written in GoodbQL for a <c>Float</c> or a <c>Double</c>.</summary>
internal static class FloatingPointLiteral
{
    /// <summary>Whether the text is a finite number in the range of <paramref name="dslType"/>.</summary>
    public static bool IsInRange(string dslType, string text)
    {
        var isNumber = double.TryParse(
            text,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var number
        );

        var limit = dslType == "Float" ? float.MaxValue : double.MaxValue;

        // NaN is within no range, and neither is the infinity a larger number parses to on some runtimes.
        return isNumber && System.Math.Abs(number) <= limit;
    }
}
