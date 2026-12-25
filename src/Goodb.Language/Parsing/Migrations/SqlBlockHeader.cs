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
    /// <c>sql</c> is the name of an entity or a module where one is named, and begins a block anywhere else: at the start
    /// of a statement, and where the <c>;</c> before it was left out, so that its body is not read as GoodbQL. A block
    /// that names no database that exists is read for both, and the parser says what is wrong with its names.
    /// </summary>
    public static SqlDialects? DialectsBefore(IReadOnlyList<Token> tokens)
    {
        var keyword = tokens.Count - 1;
        var named = default(SqlDialects);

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
        else
        {
            // 'sql postgres {' and 'sql(postgres {' are missing a parenthesis, and their body is SQL all the same.
            while (keyword >= 0 && IsUnclosedList(tokens[keyword]))
            {
                named |= Named(tokens[keyword].Text) ?? 0;
                keyword--;
            }
        }

        if (keyword < 0 || tokens[keyword] is not { Kind: TokenKind.Identifier, Text: Keyword })
        {
            return null;
        }

        if (keyword > 0 && PrecedesName(tokens[keyword - 1]))
        {
            return null;
        }

        return named == 0 ? Both : named;
    }

    // 'entity sql {', 'module sql {' and 'entity app.sql {' name what is called so.
    private static bool PrecedesName(Token token) =>
        token.Kind == TokenKind.Dot
        || token is { Kind: TokenKind.Identifier, Text: "entity" or "module" };

    private static bool IsUnclosedList(Token token) =>
        token.Kind is TokenKind.LeftParen or TokenKind.Comma
        || (token.Kind == TokenKind.Identifier && Named(token.Text) is not null);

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
