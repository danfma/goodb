namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>The <c>sql</c> or <c>sql(dialects)</c> in front of the <c>{</c> of a block.</summary>
internal static class SqlBlockHeader
{
    public const string Keyword = "sql";

    private const SqlDialects Both = SqlDialects.PostgreSql | SqlDialects.Sqlite;

    public static SqlDialects? Named(string name) =>
        name switch
        {
            "postgres" => SqlDialects.PostgreSql,
            "sqlite" => SqlDialects.Sqlite,
            _ => null,
        };

    /// <summary>
    /// The databases of the block that a <c>{</c> after these tokens opens, or <see langword="null"/> when it opens none.
    /// <c>sql</c> begins a block only at the start of a statement. A block that names no database that exists is read
    /// for both, and the parser says what is wrong with its names.
    /// </summary>
    public static SqlDialects? DialectsBefore(IReadOnlyList<Token> tokens)
    {
        var keyword = tokens.Count - 1;
        SqlDialects named = 0;

        if (keyword >= 0 && tokens[keyword].Kind == TokenKind.RightParen)
        {
            keyword--;

            while (keyword >= 0 && IsInsideList(tokens[keyword].Kind))
            {
                named |= Named(tokens[keyword].Text) ?? 0;
                keyword--;
            }

            if (keyword < 0 || tokens[keyword].Kind != TokenKind.LeftParen)
            {
                return null;
            }

            keyword--;
        }

        if (keyword < 0 || tokens[keyword] is not { Kind: TokenKind.Identifier, Text: Keyword })
        {
            return null;
        }

        var startsStatement =
            keyword == 0
            || tokens[keyword - 1].Kind
                is TokenKind.Semicolon
                    or TokenKind.LeftBrace
                    or TokenKind.RightBrace
                    // The body of the block before this one, when that one has no end.
                    or TokenKind.SqlBody;

        if (!startsStatement)
        {
            return null;
        }

        return named == 0 ? Both : named;
    }

    private static bool IsInsideList(TokenKind kind) =>
        kind
            is not (
                TokenKind.LeftParen
                or TokenKind.RightParen
                or TokenKind.LeftBrace
                or TokenKind.RightBrace
                or TokenKind.Semicolon
            );
}
