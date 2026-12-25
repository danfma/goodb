using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Migrations;

// 'sql' blocks.
internal sealed partial class MigrationParser
{
    // sql := "sql" [ "(" dialect { "," dialect } ")" ] "{" text "}"
    private SqlBlock? ReadSql()
    {
        var keyword = _tokens.Advance();

        if (ReadDialects() is not { } dialects)
        {
            SkipRestOfBlock();

            return null;
        }

        // The lexer reads a body where 'sql' starts a statement; elsewhere there is none to take.
        if (_tokens.Current.Kind != TokenKind.LeftBrace || _tokens.Peek.Kind != TokenKind.SqlBody)
        {
            Expected("'{' after 'sql'");
            SkipRestOfBlock();

            return null;
        }

        var openBrace = _tokens.Advance();
        var body = _tokens.Advance();
        var end = SqlBlockScanner.FindEnd(_text, openBrace.Start, dialects);

        if (end.Problem is { } problem)
        {
            _tokens.Report(
                DiagnosticDescriptors.InvalidSqlBlock,
                end.ProblemStart < body.Start
                    ? _tokens.LocationOf(keyword)
                    : _tokens.LocationOf(TokenAt(body, end.ProblemStart)),
                problem
            );
        }
        else if (_isWithoutTransaction && end.StatementCount != 1)
        {
            _tokens.Report(
                DiagnosticDescriptors.InvalidWithoutTransaction,
                _tokens.LocationOf(keyword),
                "one statement in each sql block of a migration without a transaction."
            );
        }

        // Without an end the body runs to the end of the file, and there is nothing more to say.
        if (end.CloseBrace is not null)
        {
            ExpectClosingBrace("the 'sql' block");
        }

        return new SqlBlock(dialects, body.Text, LocationOfBody(body), _tokens.LocationOf(keyword));
    }

    // The databases named, or both when none is named; null once a list that cannot be read is reported.
    private SqlDialects? ReadDialects()
    {
        if (!_tokens.Accept(TokenKind.LeftParen))
        {
            return SqlDialects.PostgreSql | SqlDialects.Sqlite;
        }

        var named = default(SqlDialects);

        do
        {
            if (
                _tokens.Current.Kind != TokenKind.Identifier
                || SqlBlockHeader.Named(_tokens.Current.Text) is not { } dialect
                || (named & dialect) != 0
            )
            {
                Expected("'postgres' or 'sqlite', each once,");

                return null;
            }

            _tokens.Advance();
            named |= dialect;
        } while (_tokens.Accept(TokenKind.Comma));

        return _tokens.Expect(TokenKind.RightParen, "')' to close 'sql('") ? named : null;
    }

    // Up to the '}', which is not part of it.
    private LocationInfo LocationOfBody(Token body)
    {
        var end = TokenAt(body, body.Start + body.Length);

        return new LocationInfo(
            _tokens.FilePath,
            new TextSpan(body.Start, body.Length),
            new LinePositionSpan(
                new LinePosition(body.Line, body.Column),
                new LinePosition(end.Line, end.Column)
            )
        );
    }

    // An empty token at a place inside the body, which starts where the body does or after it.
    private Token TokenAt(Token body, int index)
    {
        var line = body.Line;
        var column = body.Column;

        for (var i = body.Start; i < index; i++)
        {
            if (Lexer.EndsLine(_text, i))
            {
                line++;
                column = 0;
            }
            else
            {
                column++;
            }
        }

        return new Token(TokenKind.SqlBody, string.Empty, index, 0, line, column);
    }
}
