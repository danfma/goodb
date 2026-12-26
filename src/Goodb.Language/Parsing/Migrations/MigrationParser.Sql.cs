using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.SourceGeneration.Parsing.Migrations;

// 'sql' blocks.
internal sealed partial class MigrationParser
{
    // sql := [ database "::" ] "sql" "{" text "}"
    private SqlBlock? ReadSql()
    {
        var keyword = _tokens.Advance();

        if (StartsRemovedList())
        {
            RefuseRemovedForm(keyword);

            return null;
        }

        return ReadSqlBody(keyword, SqlDialects.PostgreSql | SqlDialects.Sqlite);
    }

    // What exists in one database only is written after its name; 'sql' is the one such statement.
    private SqlBlock? ReadDatabaseSql()
    {
        var database = _tokens.Advance();
        _tokens.Advance();

        if (SqlBlockHeader.Named(database.Text) is not { } dialect)
        {
            _tokens.Report(
                DiagnosticDescriptors.UnknownDatabase,
                _tokens.LocationOf(database),
                database.Text,
                DatabaseName.Listed()
            );

            SkipRestOfBlock();

            return null;
        }

        if (!_tokens.IsKeyword(SqlBlockHeader.Keyword))
        {
            Expected($"'sql' after '{database.Text}::'");
            SkipRestOfBlock();

            return null;
        }

        return ReadSqlBody(_tokens.Advance(), dialect);
    }

    private bool StartsDatabaseStatement() =>
        _tokens.Current.Kind == TokenKind.Identifier && _tokens.Peek.Kind == TokenKind.DoubleColon;

    // 'sql(postgres)', and 'sql postgres' which lacks its parentheses.
    private bool StartsRemovedList() =>
        _tokens.Current.Kind == TokenKind.LeftParen
        || (
            _tokens.Current.Kind == TokenKind.Identifier
            && _tokens.Peek.Kind != TokenKind.DoubleColon
            && DatabaseName.Named(_tokens.Current.Text) is not null
        );

    // ORM105, with what to write in its place; the block is not read.
    private void RefuseRemovedForm(Token keyword)
    {
        var named = default(SqlDialects);
        var namesAnother = false;

        while (
            _tokens.Current.Kind
                is not (
                    TokenKind.LeftBrace
                    or TokenKind.RightBrace
                    or TokenKind.Semicolon
                    or TokenKind.EndOfFile
                )
        )
        {
            var token = _tokens.Advance();

            if (token.Kind == TokenKind.Identifier)
            {
                named |= SqlBlockHeader.Named(token.Text) ?? 0;
                namesAnother |= DatabaseName.Named(token.Text) is null;
            }
        }

        _tokens.Report(
            DiagnosticDescriptors.RemovedDeclarationSyntax,
            _tokens.LocationOf(keyword),
            $"'{_tokens.TextFrom(keyword)}'",
            ReplacementOf(namesAnother ? default : named)
        );

        SkipRestOfBlock();
    }

    private static string ReplacementOf(SqlDialects named) =>
        named switch
        {
            SqlDialects.PostgreSql => "'postgres::sql'",
            SqlDialects.Sqlite => "'sqlite::sql'",
            SqlDialects.PostgreSql | SqlDialects.Sqlite => "'sql'",
            _ => "'sql', 'postgres::sql' or 'sqlite::sql'",
        };

    private SqlBlock? ReadSqlBody(Token keyword, SqlDialects dialects)
    {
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
