namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>The values that the chains give a column of SQLite, by the type of its member.</summary>
internal static class SqliteChainValues
{
    /// <summary>
    /// The value of a column in a row, as SQL: one to each row of a table, another to each column of one type in a row.
    /// Numbers stay within 10, which every bound of a random schema takes.
    /// </summary>
    /// <param name="type">The type of the member.</param>
    /// <param name="row">SQL of the number of the row in its table, from 1.</param>
    /// <param name="place">The place of the column among those of its type.</param>
    public static string Of(string type, int row, int place)
    {
        var small = (row + place - 1) % 10 + 1;

        return type switch
        {
            _ when type.StartsWith("Map<", StringComparison.Ordinal) =>
                $"json_object('k', {small})",
            _ when type.EndsWith('>') =>
                $"json_array({Of(type[(type.IndexOf('<') + 1)..^1], row, place)})",
            "Byte" or "Short" or "Int" or "Long" or "Float" or "Double" => $"{small}",
            "Decimal" => $"'{small}'",
            "Bool" => $"{(row + place) % 2}",
            "DateTime" => $"'2000-01-{small:D2}T00:00:00.0000000Z'",
            "Uuid" => $"'00000000-0000-0000-{place:D4}-{row:D12}'",
            "Char" => $"'{(char)('A' + (row + place - 1) % 26)}'",
            "String" => $"'s{row}k{place}'",
            _ => throw new NotSupportedException($"No value for a column of {type}."),
        };
    }

    /// <summary>A query of one column, <c>v</c>, of the values that a column of a type may be filled with.</summary>
    public static string CandidatesOf(string type)
    {
        const string Ten =
            "WITH RECURSIVE g(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM g WHERE n < 10) SELECT ";

        const string Forty =
            "WITH RECURSIVE g(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM g WHERE n < 40) SELECT ";

        return type switch
        {
            _ when type.StartsWith("Map<", StringComparison.Ordinal) => Forty
                + "json_object('k', n) AS v FROM g",
            _ when type.EndsWith('>') =>
                $"SELECT json_array(v) AS v FROM ({CandidatesOf(type[(type.IndexOf('<') + 1)..^1])})",
            "Bool" => "SELECT 0 AS v UNION ALL SELECT 1",
            "Uuid" => Forty + "printf('00000000-0000-0000-0000-%012d', n) AS v FROM g",
            "String" => Forty + "'f' || n AS v FROM g",
            "Char" => Forty + "char(96 + n) AS v FROM g WHERE n <= 26",
            "DateTime" => Forty + "printf('2001-01-01T00:00:%02d.0000000Z', n) AS v FROM g",
            "Decimal" => Ten + "CAST(n AS TEXT) AS v FROM g",
            _ => Ten + "n AS v FROM g",
        };
    }
}
