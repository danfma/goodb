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
    private readonly DatabaseName _database;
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
        var isPostgres = dialect == SqlDialects.PostgreSql;
        _database = isPostgres ? DatabaseName.PostgreSql : DatabaseName.Sqlite;
        _statements = new SqlStatements(isPostgres);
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

    private void ReadPiece()
    {
        var piece = SqlPieces.At(_text, _pos, _database);

        if (piece.Kind is not (SqlPieceKind.Blank or SqlPieceKind.Comment))
        {
            Count(piece);
        }

        if (piece.IsClosed)
        {
            _pos = piece.End;
        }
        else
        {
            Unterminated(NameOf(piece.Kind), _pos);
        }
    }

    // What a piece that is neither blank nor a comment says of the statements.
    private void Count(SqlPiece piece)
    {
        switch (piece.Kind)
        {
            case SqlPieceKind.Word:
                _statements.Word(
                    _text.Substring(_pos, piece.End - _pos),
                    _pos,
                    afterDot: _pos > 0 && _text[_pos - 1] == '.'
                );
                break;
            case SqlPieceKind.NumberedParameter:
                _statements.NumberedParameter();
                break;
            case SqlPieceKind.Symbol:
                CountSymbol(_text[_pos]);
                break;
            default:
                _statements.Token();
                break;
        }
    }

    private void CountSymbol(char symbol)
    {
        switch (symbol)
        {
            case ';':
                _statements.Semicolon(_pos);
                break;
            case '(' or ')':
                _statements.Parenthesis(symbol);
                break;
            case '{':
                _braces++;
                break;
            case '}':
                _braces--;
                break;
            default:
                _statements.Token();
                break;
        }
    }

    private void Unterminated(string what, int start)
    {
        _unterminated = $"the {what} that starts here is not closed.";
        _unterminatedStart = start;
        _pos = _text.Length;
    }

    private static string NameOf(SqlPieceKind kind) =>
        kind switch
        {
            SqlPieceKind.Comment => "comment",
            SqlPieceKind.QuotedName => "quoted name",
            SqlPieceKind.DollarQuoted => "dollar quote",
            _ => "string",
        };
}
