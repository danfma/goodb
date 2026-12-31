using System.Globalization;
using System.Linq;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A number written in GoodbQL for a <c>Decimal</c>.</summary>
internal static class DecimalLiteral
{
    // What a double holds exactly; SQLite reads a longer number as one.
    private const int DoubleDigits = 15;

    public static bool TryParse(string text, out decimal value) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>Whether a <c>decimal</c> holds every digit of the number, which C# rounds without a word.</summary>
    public static bool IsExact(string text) =>
        TryParse(text, out var value)
        && Significant(value.ToString(CultureInfo.InvariantCulture))
            == Significant(text.Split('e', 'E')[0]);

    private static string Significant(string number) =>
        string.Concat(number.Where(char.IsDigit)).Trim('0');

    /// <summary>The literal in a constraint: quoted when it would lose digits as a number.</summary>
    public static string Sql(string text) =>
        text.Where(char.IsDigit).SkipWhile(x => x == '0').Count() > DoubleDigits
            ? "'" + text.Replace("'", "''") + "'"
            : text;
}
