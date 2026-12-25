using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.SourceGeneration.Emit;

/// <summary>
/// The C# that builds a positional placeholder at run time, for the statements whose filters are optional (fragment
/// selection, not SQL compilation). PostgreSQL writes <c>"$" + n</c>; SQLite <c>"@p" + n</c>.
/// </summary>
internal static class DynamicPlaceholder
{
    /// <param name="renderer">The dialect.</param>
    /// <param name="index">The variable that holds the bind number.</param>
    public static string Of(ISqlDialectRenderer renderer, string index) =>
        "\""
        + Prefix(renderer)
        + "\" + "
        + index
        + ".ToString(global::System.Globalization.CultureInfo.InvariantCulture)";

    private static string Prefix(ISqlDialectRenderer renderer) =>
        renderer switch
        {
            PostgreSqlRenderer => "$",
            SqliteRenderer => "@p",
            _ => throw new System.NotSupportedException(
                $"No placeholder for the dialect {renderer.EnumMember}."
            ),
        };
}
