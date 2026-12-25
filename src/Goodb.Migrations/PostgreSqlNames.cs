using System.Text;

namespace Goodb.Migrations;

/// <summary>The names PostgreSQL gives and keeps, which take no more than 63 bytes.</summary>
internal static class PostgreSqlNames
{
    private const int NameBytes = 63;

    // What PostgreSQL leaves of a table name to make `{table}_pkey` fit in a name.
    private const int TableBytesInKeyName = 58;

    public static bool Fits(string name) => Encoding.UTF8.GetByteCount(name) <= NameBytes;

    /// <summary>What the database holds of a name.</summary>
    public static string AsStored(string name) => Start(name, NameBytes);

    /// <summary>The name of the key that a column of the table declares.</summary>
    public static string OfColumnKey(string table) => Start(table, TableBytesInKeyName) + "_pkey";

    // The longest beginning of the name that takes no more than `limit` bytes and splits no character.
    private static string Start(string name, int limit)
    {
        var bytes = 0;
        var kept = new StringBuilder(name.Length);

        foreach (var rune in name.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;

            if (bytes > limit)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        return kept.ToString();
    }
}
