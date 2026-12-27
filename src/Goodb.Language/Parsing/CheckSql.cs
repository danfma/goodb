using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The SQL of a <c>check</c> (061), which Goodb writes as it is, in parentheses. It is known to stay in them for every
/// database that it is written for: nothing else of it is read.
/// </summary>
internal readonly record struct CheckSql
{
    private CheckSql(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// The SQL, or <see langword="null"/> and what would take it out of its parentheses. A text of every database is
    /// read by the rules of each.
    /// </summary>
    /// <param name="text">The SQL, with the escapes of the schema already read.</param>
    /// <param name="database">The one database it is written for, or <see langword="null"/> for every one.</param>
    /// <param name="problem">What is wrong with it, or <see langword="null"/>.</param>
    public static CheckSql? TryFrom(string text, DatabaseName? database, out string? problem)
    {
        var databases = database is { } one ? [one] : DatabaseName.All;

        problem = ProblemOf(text, databases);

        return problem is null ? new CheckSql(text) : null;
    }

    public static implicit operator string(CheckSql self) => self.Value;

    /// <summary>
    /// Whether the SQL of PostgreSQL has the name outside its texts, quoted as an identifier or not, in any case of
    /// letters. It is not read further, so the name may be of something else.
    /// </summary>
    public bool MayName(string column)
    {
        for (var at = 0; at < Value.Length; at++)
        {
            var end = EndOfTextAt(Value, at, isPostgreSql: true);
            var isQuotedName = Value[at] == '"';

            if (end == at && IsOfAWord(Value[at]))
            {
                end = EndOfWord(Value, at);

                if (IsSameName(Value.Substring(at, end - at + 1), column))
                {
                    return true;
                }
            }
            else if (isQuotedName && IsSameName(Value.Substring(at + 1, end - at - 1), column))
            {
                return true;
            }

            at = end;
        }

        return false;
    }

    private static string? ProblemOf(string text, IReadOnlyList<DatabaseName> databases)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "it is empty";
        }

        if (text.Contains("\0"))
        {
            return "it holds a NUL character";
        }

        foreach (var database in databases)
        {
            if (ProblemFor(text, database) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static string? ProblemFor(string text, DatabaseName database)
    {
        var isPostgreSql = database == DatabaseName.PostgreSql;
        var depth = 0;

        for (var at = 0; at < text.Length; at++)
        {
            var c = text[at];
            var next = at + 1 < text.Length ? text[at + 1] : '\0';

            switch (c)
            {
                case '(':
                    depth++;
                    continue;
                case ')' when depth == 0:
                    return "a ')' closes no '(' of its own";
                case ')':
                    depth--;
                    continue;
                case ';':
                    return "a ';' outside a quoted text ends the statement";
                case '-' when next == '-':
                case '/' when next == '*':
                    return "a comment outside a quoted text would take what follows it";
            }

            var end = EndOfTextAt(text, at, isPostgreSql);

            if (end < 0)
            {
                return $"the quote that starts with '{c}' is not closed";
            }

            at = end;
        }

        return depth == 0 ? null : "a '(' is not closed";
    }

    // The last character of the quoted text or identifier that starts here; 'start' when none does, and -1 when it is
    // not closed.
    private static int EndOfTextAt(string text, int start, bool isPostgreSql) =>
        text[start] switch
        {
            '\'' when isPostgreSql && IsEscapeString(text, start) => EndOfEscapeString(text, start),
            '\'' => EndOfQuoted(text, start, '\'', escapes: false),
            '"' => EndOfQuoted(text, start, '"', escapes: false),
            '`' when !isPostgreSql => EndOfQuoted(text, start, '`', escapes: false),
            '[' when !isPostgreSql => text.IndexOf(']', start + 1),
            '$' when isPostgreSql && DollarTag(text, start) is { } tag => EndOfDollarQuoted(
                text,
                start,
                tag
            ),
            _ => start,
        };

    // An E'…' goes on in a quoted text that only blanks with a new line among them separate from it.
    private static int EndOfEscapeString(string text, int start)
    {
        var end = EndOfQuoted(text, start, '\'', escapes: true);

        while (end >= 0 && ContinuationAfter(text, end) is { } quote)
        {
            end = EndOfQuoted(text, quote, '\'', escapes: true);
        }

        return end;
    }

    private static int? ContinuationAfter(string text, int closing)
    {
        var hasNewLine = false;

        for (var at = closing + 1; at < text.Length; at++)
        {
            if (!char.IsWhiteSpace(text[at]))
            {
                return hasNewLine && text[at] == '\'' ? at : null;
            }

            hasNewLine |= text[at] is '\n' or '\r';
        }

        return null;
    }

    private static int EndOfDollarQuoted(string text, int start, string tag)
    {
        var close = text.IndexOf(tag, start + tag.Length, System.StringComparison.Ordinal);

        return close < 0 ? -1 : close + tag.Length - 1;
    }

    // The place of the quote that closes the one at 'start', or -1. A quote that is doubled is part of the text.
    private static int EndOfQuoted(string text, int start, char quote, bool escapes)
    {
        for (var at = start + 1; at < text.Length; at++)
        {
            if (escapes && text[at] == '\\')
            {
                at++;
            }
            else if (text[at] == quote)
            {
                if (at + 1 >= text.Length || text[at + 1] != quote)
                {
                    return at;
                }

                at++;
            }
        }

        return -1;
    }

    // E'…' of PostgreSQL, where a backslash escapes. The E is a word of its own.
    private static bool IsEscapeString(string text, int quote) =>
        quote > 0 && text[quote - 1] is 'e' or 'E' && (quote == 1 || !IsOfAWord(text[quote - 2]));

    // '$$' or '$tag$', which opens a text of PostgreSQL; null for a '$' of a name or of a parameter.
    private static string? DollarTag(string text, int start)
    {
        if (start > 0 && IsOfAWord(text[start - 1]) && !EndsANumber(text, start))
        {
            return null;
        }

        var at = start + 1;

        if (at < text.Length && char.IsDigit(text[at]))
        {
            return null;
        }

        while (at < text.Length && text[at] != '$' && IsOfAWord(text[at]))
        {
            at++;
        }

        return at < text.Length && text[at] == '$' ? text.Substring(start, at - start + 1) : null;
    }

    // A '$' ends a number, so that what follows it may open a dollar quote.
    private static bool EndsANumber(string text, int end)
    {
        var start = end;

        while (start > 0 && text[start - 1] != '$' && IsOfAWord(text[start - 1]))
        {
            start--;
        }

        return start < end && char.IsDigit(text[start]);
    }

    private static int EndOfWord(string text, int start)
    {
        var end = start;

        while (end + 1 < text.Length && IsOfAWord(text[end + 1]))
        {
            end++;
        }

        return end;
    }

    private static bool IsSameName(string written, string column) =>
        string.Equals(written, column, System.StringComparison.OrdinalIgnoreCase);

    private static bool IsOfAWord(char value) =>
        char.IsLetterOrDigit(value) || value is '_' or '$' || value > 127;
}
