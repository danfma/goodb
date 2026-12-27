namespace Goodb.SourceGeneration.Parsing;

/// <summary>What one piece of SQL is to the database that reads it.</summary>
internal enum SqlPieceKind
{
    Blank,
    Comment,
    String,
    QuotedName,
    DollarQuoted,

    /// <summary>A <c>$name</c>, <c>@name</c>, <c>:name</c> or <c>#name</c> of SQLite.</summary>
    Variable,

    /// <summary>A <c>$1</c> of PostgreSQL.</summary>
    NumberedParameter,
    Number,
    Word,

    /// <summary>One character that is none of the above.</summary>
    Symbol,
}

/// <param name="Kind">What it is.</param>
/// <param name="End">The index after it.</param>
/// <param name="IsClosed">False for a quoted text or a comment that the text ends in.</param>
internal readonly record struct SqlPiece(SqlPieceKind Kind, int End, bool IsClosed = true);

/// <summary>
/// The lexical rules of the SQL of each database, as far as Goodb reads it (a <c>sql</c> block of a migration, and the
/// SQL of a <c>check</c>): what is quoted or a comment, so that nothing in it is taken for what surrounds it.
/// </summary>
internal static class SqlPieces
{
    /// <summary>The piece that starts at <paramref name="start"/>. Each character is read a bounded number of times.</summary>
    public static SqlPiece At(string text, int start, DatabaseName database)
    {
        var isPostgreSql = database == DatabaseName.PostgreSql;
        var current = text[start];
        var next = CharAt(text, start + 1);

        return current switch
        {
            ' ' or '\t' or '\r' or '\n' or '\f' or '\v' => new(SqlPieceKind.Blank, start + 1),
            '-' when next == '-' => LineComment(text, start, isPostgreSql),
            '/' when next == '*' => BlockComment(text, start, isPostgreSql),
            '\'' => Quoted(text, start, SqlPieceKind.String),
            '"' => Quoted(text, start, SqlPieceKind.QuotedName),
            '`' when !isPostgreSql => Quoted(text, start, SqlPieceKind.QuotedName),
            '[' when !isPostgreSql => Past(text, start, start + 1, "]", SqlPieceKind.QuotedName),
            '$' when isPostgreSql => Dollar(text, start),
            '$' or '@' or ':' or '#' when !isPostgreSql && IsNameCharacter(next) => Variable(
                text,
                start
            ),
            >= '0' and <= '9' => Number(text, start),
            _ when current != '$' && IsNameCharacter(current) => Word(text, start, isPostgreSql),
            _ => new(SqlPieceKind.Symbol, start + 1),
        };
    }

    // PostgreSQL ends a '--' comment at either end of line, SQLite at '\n' alone.
    private static SqlPiece LineComment(string text, int start, bool isPostgreSql)
    {
        var at = start;

        while (at < text.Length && !(text[at] == '\n' || (isPostgreSql && text[at] == '\r')))
        {
            at++;
        }

        return new(SqlPieceKind.Comment, at);
    }

    // PostgreSQL nests them.
    private static SqlPiece BlockComment(string text, int start, bool isPostgreSql)
    {
        var depth = 1;
        var at = start + 2;

        while (at < text.Length && depth > 0)
        {
            if (text[at] == '*' && CharAt(text, at + 1) == '/')
            {
                depth--;
                at += 2;
            }
            else if (isPostgreSql && text[at] == '/' && CharAt(text, at + 1) == '*')
            {
                depth++;
                at += 2;
            }
            else
            {
                at++;
            }
        }

        return new(SqlPieceKind.Comment, at, depth == 0);
    }

    // The quote doubled stands for itself.
    private static SqlPiece Quoted(string text, int start, SqlPieceKind kind)
    {
        var quote = text[start];

        for (var at = start + 1; at < text.Length; at++)
        {
            if (text[at] != quote)
            {
                continue;
            }

            if (CharAt(text, at + 1) != quote)
            {
                return new(kind, at + 1);
            }

            at++;
        }

        return Unclosed(text, kind);
    }

    // E'…', and the parts that continue it on further lines, which PostgreSQL reads by the same rules.
    private static SqlPiece EscapeString(string text, int quote)
    {
        var at = quote + 1;

        while (at < text.Length)
        {
            var current = text[at];

            if (current == '\\')
            {
                at = System.Math.Min(at + 2, text.Length);
            }
            else if (current != '\'')
            {
                at++;
            }
            else if (CharAt(text, at + 1) == '\'')
            {
                at += 2;
            }
            else if (ContinuationAfter(text, at + 1) is { } next)
            {
                at = next + 1;
            }
            else
            {
                return new(SqlPieceKind.String, at + 1);
            }
        }

        return Unclosed(text, SqlPieceKind.String);
    }

    // The quote that continues a string that closed before `from`: only blanks and '--' comments, with a new line among
    // them, stand between.
    private static int? ContinuationAfter(string text, int from)
    {
        var at = from;
        var hasNewLine = false;

        while (at < text.Length)
        {
            var current = text[at];

            if (current is '\n' or '\r')
            {
                hasNewLine = true;
                at++;
            }
            else if (current is ' ' or '\t' or '\f' or '\v')
            {
                at++;
            }
            else if (current == '-' && CharAt(text, at + 1) == '-')
            {
                at = LineComment(text, at, isPostgreSql: true).End;
            }
            else
            {
                return hasNewLine && current == '\'' ? at : null;
            }
        }

        return null;
    }

    // '$tag$ … $tag$' or '$$ … $$', and '$1'; otherwise '$' stands alone.
    private static SqlPiece Dollar(string text, int start)
    {
        var end = start + 1;

        if (CharAt(text, end) is >= '0' and <= '9')
        {
            while (CharAt(text, end) is >= '0' and <= '9')
            {
                end++;
            }

            return new(SqlPieceKind.NumberedParameter, end);
        }

        while (IsNameCharacter(CharAt(text, end)) && text[end] != '$')
        {
            end++;
        }

        if (CharAt(text, end) != '$')
        {
            return new(SqlPieceKind.Symbol, start + 1);
        }

        var delimiter = text.Substring(start, end + 1 - start);

        return Past(text, start, end + 1, delimiter, SqlPieceKind.DollarQuoted);
    }

    // '$name', '@name', ':name' and '#name' of SQLite, with the '::' and the '(…)' without blanks that such a name takes.
    private static SqlPiece Variable(string text, int start)
    {
        var at = start + 1;

        while (
            IsNameCharacter(CharAt(text, at))
            || (CharAt(text, at) == ':' && CharAt(text, at + 1) == ':')
        )
        {
            at += text[at] == ':' ? 2 : 1;
        }

        if (CharAt(text, at) != '(')
        {
            return new(SqlPieceKind.Variable, at);
        }

        var end = at + 1;

        while (end < text.Length && text[end] is not (')' or ' ' or '\t' or '\r' or '\n' or '\f'))
        {
            end++;
        }

        // Without the ')', what was read is one token that SQLite refuses; reading it again for the next name would not
        // end in time.
        return new(SqlPieceKind.Variable, CharAt(text, end) == ')' ? end + 1 : end);
    }

    // A '$' ends a number: what follows it may open a dollar quote.
    private static SqlPiece Number(string text, int start)
    {
        var end = start;

        while (IsNameCharacter(CharAt(text, end)) && text[end] != '$')
        {
            end++;
        }

        return new(SqlPieceKind.Number, end);
    }

    private static SqlPiece Word(string text, int start, bool isPostgreSql)
    {
        var end = start;

        while (IsNameCharacter(CharAt(text, end)))
        {
            end++;
        }

        // Only a whole word 'E' starts a string with backslash escapes.
        var startsEscapes =
            isPostgreSql
            && end == start + 1
            && text[start] is 'e' or 'E'
            && CharAt(text, end) == '\'';

        return startsEscapes ? EscapeString(text, end) : new(SqlPieceKind.Word, end);
    }

    // Up to the next `closing` at or after `from`. A closing of several characters starts with '$', which its inside
    // does not hold, so no character is compared more than twice.
    private static SqlPiece Past(
        string text,
        int start,
        int from,
        string closing,
        SqlPieceKind kind
    )
    {
        for (
            var at = text.IndexOf(closing[0], from);
            at >= 0;
            at = text.IndexOf(closing[0], at + 1)
        )
        {
            if (string.CompareOrdinal(text, at, closing, 0, closing.Length) == 0)
            {
                return new(kind, at + closing.Length);
            }
        }

        return Unclosed(text, kind);
    }

    private static SqlPiece Unclosed(string text, SqlPieceKind kind) =>
        new(kind, text.Length, IsClosed: false);

    private static char CharAt(string text, int index) => index < text.Length ? text[index] : '\0';

    // Every character beyond ASCII is part of a name for both databases.
    private static bool IsNameCharacter(char c) =>
        c
            is >= 'a'
                and <= 'z'
                or >= 'A'
                and <= 'Z'
                or >= '0'
                and <= '9'
                or '_'
                or '$'
                or >= '\u0080';
}
