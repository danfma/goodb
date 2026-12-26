namespace Goodb.SharedParts;

/// <summary>
/// The text with which a statement fails when a shared part of a key is not that of the row (040). The renderers write
/// it into the SQL and the providers read it from the failure of the database. It names members and holds no value.
/// </summary>
internal static class SharedPartMarker
{
    private const string Opening = "goodb-shared-part|";

    public static string Write(string entity, string reference, string member) =>
        Opening + entity + "|" + reference + "|" + member + "|";

    /// <summary>The names in <paramref name="failure"/>, or null when it is not such a failure.</summary>
    public static (string Entity, string Reference, string Member)? Read(string failure)
    {
        var start = failure.IndexOf(Opening, System.StringComparison.Ordinal);

        if (start < 0)
        {
            return null;
        }

        var names = failure.Substring(start + Opening.Length).Split('|');

        return names.Length > 3 ? (names[0], names[1], names[2]) : null;
    }
}
