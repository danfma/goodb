using System.Text;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

internal enum SqliteTokenKind
{
    /// <summary>A bare word: a keyword, a name or a number.</summary>
    Word,

    /// <summary>A name in quotes, brackets or backticks.</summary>
    Name,

    /// <summary>A literal in single quotes.</summary>
    Text,

    Symbol,
}

/// <summary>A token of a statement of SQLite; <paramref name="Value"/> is what it names, without quotes.</summary>
internal readonly record struct SqliteToken(SqliteTokenKind Kind, string Value)
{
    public bool Is(string word) =>
        Kind is SqliteTokenKind.Word or SqliteTokenKind.Symbol
        && SqliteNameComparer.Instance.Equals(Value, word);

    /// <summary>As two statements that say one thing write it: SQLite ignores the case of names and keywords.</summary>
    public override string ToString() =>
        Kind == SqliteTokenKind.Text
            ? "'" + Value.Replace("'", "''") + "'"
            : SqliteNameComparer.Fold(Value);

    /// <summary>The tokens of a statement, without its comments.</summary>
    /// <returns>Null when a quote or a comment is not closed.</returns>
    public static List<SqliteToken>? Of(string sql)
    {
        var tokens = new List<SqliteToken>();

        var at = 0;

        while (at < sql.Length)
        {
            at = Read(sql, at, tokens);

            if (at < 0)
            {
                return null;
            }
        }

        return tokens;
    }

    // Reads what starts at a place, and gives where the next one does; -1 for what does not end.
    private static int Read(string sql, int at, List<SqliteToken> tokens)
    {
        var first = sql[at];

        if (char.IsWhiteSpace(first))
        {
            return at + 1;
        }

        if (sql.AsSpan(at).StartsWith("--"))
        {
            var end = sql.IndexOf('\n', at);

            return end < 0 ? sql.Length : end + 1;
        }

        if (sql.AsSpan(at).StartsWith("/*"))
        {
            var end = sql.IndexOf("*/", at + 2, StringComparison.Ordinal);

            return end < 0 ? -1 : end + 2;
        }

        return first switch
        {
            '\'' => Quoted(sql, at, '\'', SqliteTokenKind.Text, tokens),
            '"' or '`' => Quoted(sql, at, first, SqliteTokenKind.Name, tokens),
            '[' => Quoted(sql, at, ']', SqliteTokenKind.Name, tokens),
            _ when IsOfANumber(sql, at) => Number(sql, at, tokens),
            _ when IsOfAWord(first) => Word(sql, at, tokens),
            _ => Symbol(sql, at, tokens),
        };
    }

    private static int Quoted(
        string sql,
        int at,
        char close,
        SqliteTokenKind kind,
        List<SqliteToken> tokens
    )
    {
        var value = new StringBuilder();

        for (var i = at + 1; i < sql.Length; i++)
        {
            if (sql[i] != close)
            {
                value.Append(sql[i]);
            }
            else if (close != ']' && i + 1 < sql.Length && sql[i + 1] == close)
            {
                value.Append(close);
                i++;
            }
            else
            {
                tokens.Add(new SqliteToken(kind, value.ToString()));

                return i + 1;
            }
        }

        return -1;
    }

    private static int Word(string sql, int at, List<SqliteToken> tokens)
    {
        var end = at;

        while (end < sql.Length && IsOfAWord(sql[end]))
        {
            end++;
        }

        tokens.Add(new SqliteToken(SqliteTokenKind.Word, sql[at..end]));

        return end;
    }

    // A number is one token, with its point and the sign of its exponent.
    private static int Number(string sql, int at, List<SqliteToken> tokens)
    {
        var end = at + 1;

        while (
            end < sql.Length
            && (IsOfAWord(sql[end]) || sql[end] == '.' || IsSignOfExponent(sql, at, end))
        )
        {
            end++;
        }

        tokens.Add(new SqliteToken(SqliteTokenKind.Word, sql[at..end]));

        return end;
    }

    private static bool IsOfANumber(string sql, int at) =>
        char.IsAsciiDigit(sql[at])
        || (sql[at] == '.' && at + 1 < sql.Length && char.IsAsciiDigit(sql[at + 1]));

    // Not of a number in base 16, where an 'e' is a digit.
    private static bool IsSignOfExponent(string sql, int from, int at) =>
        sql[at] is '+' or '-'
        && sql[at - 1] is 'e' or 'E'
        && !sql.AsSpan(from).StartsWith("0x", StringComparison.OrdinalIgnoreCase);

    private static int Symbol(string sql, int at, List<SqliteToken> tokens)
    {
        tokens.Add(new SqliteToken(SqliteTokenKind.Symbol, sql[at].ToString()));

        return at + 1;
    }

    private static bool IsOfAWord(char value) =>
        char.IsLetterOrDigit(value) || value is '_' or '$' || value > 127;
}
