namespace Goodb.PostgreSql;

/// <summary>
/// A list of names as one text, since a session of a caller's data source may send no arrays. Its items are divided by
/// the character 1, and those of a list within an item by the character 2: no role holds either (<c>ORM520</c>).
/// </summary>
internal static class TextList
{
    private const char Divider = '\u0001';

    private const char InnerDivider = '\u0002';

    public static string Of(IEnumerable<string> items) => string.Join(Divider, items);

    public static string OfInner(IEnumerable<string> items) => string.Join(InnerDivider, items);

    /// <summary>The array of a list, in SQL.</summary>
    public static string Items(string list) =>
        $"pg_catalog.string_to_array({list}, pg_catalog.chr({(int)Divider}))";

    /// <summary>The array of a list within an item, in SQL.</summary>
    public static string InnerItems(string list) =>
        $"pg_catalog.string_to_array({list}, pg_catalog.chr({(int)InnerDivider}))";
}
