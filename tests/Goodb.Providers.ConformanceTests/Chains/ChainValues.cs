namespace Goodb.Providers.ConformanceTests.Chains;

/// <summary>
/// The value that the rules of the chains give a column in a row, as SQL: one to each row of a table, another to each
/// column of one type in a row, so that a <c>unique</c> and a <c>check(a != b)</c> hold. Numbers stay within 10, which
/// every bound of a random schema takes.
/// </summary>
internal static class ChainValues
{
    /// <param name="type">The type as PostgreSQL writes it.</param>
    /// <param name="row">SQL of the number of the row in its table, from 1.</param>
    /// <param name="column">The place of the column among those of its type.</param>
    public static string Of(string type, string row, int column)
    {
        var small = $"((({row}) + {column} - 1) % 10 + 1)";

        return type switch
        {
            _ when type.EndsWith("[]", StringComparison.Ordinal) =>
                $"ARRAY[{Of(type[..^2], row, column)}]",
            "integer" or "bigint" or "smallint" or "double precision" => small,
            "boolean" => $"((({row}) + {column}) % 2 = 0)",
            "json" or "jsonb" => $"to_json({small})::{type}",
            "timestamp with time zone" or "timestamptz" =>
                $"(timestamptz '2000-01-01' + {small} * interval '1 day')",
            "uuid" => $"md5(({row})::text || '-{column}')::uuid",
            "text" => $"('s' || ({row}) || 'k{column}')",
            "character(1)" or "character varying(1)" =>
                $"chr(64 + (({row}) + {column} - 1)::int % 26 + 1)",
            _ when type.StartsWith("numeric", StringComparison.Ordinal) => small,
            _ => throw new NotSupportedException($"No value for a column of {type}."),
        };
    }
}

/// <summary>What a row holds in a column that may be a key, with the type of the column.</summary>
internal sealed record ChainKey(string Type, string Value);
