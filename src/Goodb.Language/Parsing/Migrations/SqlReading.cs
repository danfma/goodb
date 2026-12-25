using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>
/// One database reading the body of a <c>sql</c> block, as far as it takes to know where it ends and which statements it
/// holds: what is quoted or a comment there, by the lexical rules of that database.
/// </summary>
internal sealed class SqlReading
{
    private const string Unclosed = "the 'sql' block is not closed: a '}' is missing.";

    private readonly string _text;
    private readonly int _openBrace;
    private readonly bool _isPostgres;
    private readonly SqlStatements _statements;
    private int _pos;
    private int _braces;
    private string? _unterminated;
    private int _unterminatedStart;

    /// <param name="text">The whole file.</param>
    /// <param name="openBrace">The index of the <c>{</c> of the block.</param>
    /// <param name="dialect">One database.</param>
    public SqlReading(string text, int openBrace, SqlDialects dialect)
    {
        _text = text;
        _openBrace = openBrace;
        _isPostgres = dialect == SqlDialects.PostgreSql;
        _statements = new SqlStatements(_isPostgres);
        _pos = openBrace + 1;
    }

    /// <summary>Where each statement that was read ends, when a <c>;</c> ends it.</summary>
    public IReadOnlyList<int> StatementEnds => _statements.Ends;

    /// <summary>See <see cref="SqlStatements.RefersToACallerParameter"/>.</summary>
    public bool RefersToACallerParameter => _statements.RefersToACallerParameter;

    public SqlBlockEnd Read()
    {
        while (_pos < _text.Length)
        {
            if (_text[_pos] == '}' && _braces == 0)
            {
                return End(_pos);
            }

            ReadPiece();
        }

        return End(null);
    }

    private SqlBlockEnd End(int? closeBrace)
    {
        if (_unterminated is { } what)
        {
            return new SqlBlockEnd(null, what, _statements.Count, _unterminatedStart);
        }

        if (closeBrace is null)
        {
            return new SqlBlockEnd(null, Unclosed, _statements.Count, _openBrace);
        }

        return new SqlBlockEnd(
            closeBrace,
            _statements.TransactionStatement is { } word
                ? $"'{word}' is not allowed in a 'sql' block: the migration runs in a transaction of its own."
                : null,
            _statements.Count,
            _statements.TransactionStart
        );
    }

    // One piece: blank, a comment, something quoted, a word, a number or one character.
    private void ReadPiece()
    {
        var current = _text[_pos];
        var next = At(_pos + 1);

        switch (current)
        {
            case ' ' or '\t' or '\r' or '\n' or '\f' or '\v':
                _pos++;
                break;
            case '-' when next == '-':
                SkipLineComment();
                break;
            case '/' when next == '*':
                SkipBlockComment();
                break;
            case '\'':
                _statements.Token();
                SkipQuoted('\'', "string");
                break;
            case '"':
                _statements.Token();
                SkipQuoted('"', "quoted name");
                break;
            case '`' when !_isPostgres:
                _statements.Token();
                SkipQuoted('`', "quoted name");
                break;
            case '[' when !_isPostgres:
                _statements.Token();
                SkipPast(_pos + 1, "]", "quoted name");
                break;
            case '$' when _isPostgres:
                _statements.Token();
                ReadDollar();
                break;
            case '$' or '@' or ':' or '#' when !_isPostgres && IsNameCharacter(next):
                _statements.Token();
                SkipVariable();
                break;
            case ';':
                _statements.Semicolon(_pos);
                _pos++;
                break;
            case '(' or ')':
                _statements.Parenthesis(current);
                _pos++;
                break;
            case '{':
                _braces++;
                _pos++;
                break;
            case '}':
                _braces--;
                _pos++;
                break;
            default:
                ReadWordNumberOrSymbol();
                break;
        }
    }

    private void ReadWordNumberOrSymbol()
    {
        var current = _text[_pos];
        var start = _pos;

        if (current is >= '0' and <= '9')
        {
            _statements.Token();

            // A '$' ends a number: what follows it may open a dollar quote.
            while (IsNameCharacter(At(_pos)) && At(_pos) != '$')
            {
                _pos++;
            }

            return;
        }

        if (!IsNameCharacter(current) || current == '$')
        {
            _statements.Token();
            _pos++;

            return;
        }

        while (IsNameCharacter(At(_pos)))
        {
            _pos++;
        }

        var word = _text.Substring(start, _pos - start);

        // Only a whole word 'E' starts a string with backslash escapes.
        if (_isPostgres && word is "e" or "E" && At(_pos) == '\'')
        {
            _statements.Token();
            SkipEscapeString(start);

            return;
        }

        _statements.Word(word, start, afterDot: start > 0 && _text[start - 1] == '.');
    }

    // PostgreSQL ends a '--' comment at either end of line, SQLite at '\n' alone.
    private void SkipLineComment()
    {
        while (
            _pos < _text.Length && !(_text[_pos] == '\n' || (_isPostgres && _text[_pos] == '\r'))
        )
        {
            _pos++;
        }
    }

    // PostgreSQL nests them.
    private void SkipBlockComment()
    {
        var start = _pos;
        var depth = 1;
        _pos += 2;

        while (_pos < _text.Length && depth > 0)
        {
            if (_text[_pos] == '*' && At(_pos + 1) == '/')
            {
                depth--;
                _pos += 2;
            }
            else if (_isPostgres && _text[_pos] == '/' && At(_pos + 1) == '*')
            {
                depth++;
                _pos += 2;
            }
            else
            {
                _pos++;
            }
        }

        if (depth > 0)
        {
            Unterminated("comment", start);
        }
    }

    // The quote doubled stands for itself.
    private void SkipQuoted(char quote, string what)
    {
        var start = _pos;
        _pos++;

        while (_pos < _text.Length)
        {
            if (_text[_pos] != quote)
            {
                _pos++;
            }
            else if (At(_pos + 1) == quote)
            {
                _pos += 2;
            }
            else
            {
                _pos++;

                return;
            }
        }

        Unterminated(what, start);
    }

    // E'…', and the parts that continue it on further lines, which PostgreSQL reads by the same rules.
    private void SkipEscapeString(int start)
    {
        _pos++;

        while (_pos < _text.Length)
        {
            var current = _text[_pos];

            if (current == '\\')
            {
                _pos = System.Math.Min(_pos + 2, _text.Length);
            }
            else if (current != '\'')
            {
                _pos++;
            }
            else if (At(_pos + 1) == '\'')
            {
                _pos += 2;
            }
            else if (ContinuationAfter(_pos + 1) is { } quote)
            {
                _pos = quote + 1;
            }
            else
            {
                _pos++;

                return;
            }
        }

        Unterminated("string", start);
    }

    // The quote that continues a string that closed before `from`: only blanks and '--' comments, with a new line among
    // them, stand between.
    private int? ContinuationAfter(int from)
    {
        var at = from;
        var hasNewLine = false;

        while (at < _text.Length)
        {
            var current = _text[at];

            if (current is '\n' or '\r')
            {
                hasNewLine = true;
                at++;
            }
            else if (current is ' ' or '\t' or '\f' or '\v')
            {
                at++;
            }
            else if (current == '-' && At(at + 1) == '-')
            {
                while (at < _text.Length && _text[at] is not ('\n' or '\r'))
                {
                    at++;
                }
            }
            else
            {
                return hasNewLine && current == '\'' ? at : null;
            }
        }

        return null;
    }

    // '$tag$ … $tag$' or '$$ … $$'; otherwise '$' stands alone, as in '$1'.
    private void ReadDollar()
    {
        var end = _pos + 1;

        if (At(end) is >= '0' and <= '9')
        {
            while (At(end) is >= '0' and <= '9')
            {
                end++;
            }

            _pos = end;
            _statements.NumberedParameter();

            return;
        }

        while (IsNameCharacter(At(end)) && At(end) != '$')
        {
            end++;
        }

        if (At(end) != '$')
        {
            _pos++;

            return;
        }

        var delimiter = _text.Substring(_pos, end + 1 - _pos);
        SkipPast(end + 1, delimiter, "dollar quote");
    }

    // '$name', '@name', ':name' and '#name' of SQLite, with the '::' and the '(…)' without blanks that such a name takes.
    private void SkipVariable()
    {
        _pos++;

        while (IsNameCharacter(At(_pos)) || (At(_pos) == ':' && At(_pos + 1) == ':'))
        {
            _pos += At(_pos) == ':' ? 2 : 1;
        }

        if (At(_pos) != '(')
        {
            return;
        }

        var end = _pos + 1;

        while (end < _text.Length && _text[end] is not (')' or ' ' or '\t' or '\r' or '\n' or '\f'))
        {
            end++;
        }

        // Without the ')', what was read is one token that SQLite refuses; reading it again for the next name would not
        // end in time.
        _pos = At(end) == ')' ? end + 1 : end;
    }

    // Moves past the next `closing` at or after `from`. A closing of several characters starts with '$', which its
    // inside does not hold, so no character is compared more than twice.
    private void SkipPast(int from, string closing, string what)
    {
        var start = _pos;

        for (
            var at = _text.IndexOf(closing[0], from);
            at >= 0;
            at = _text.IndexOf(closing[0], at + 1)
        )
        {
            if (string.CompareOrdinal(_text, at, closing, 0, closing.Length) == 0)
            {
                _pos = at + closing.Length;

                return;
            }
        }

        Unterminated(what, start);
    }

    private void Unterminated(string what, int start)
    {
        _unterminated = $"the {what} that starts here is not closed.";
        _unterminatedStart = start;
        _pos = _text.Length;
    }

    private char At(int index) => index < _text.Length ? _text[index] : '\0';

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
