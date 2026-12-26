namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>The <c>sql</c> or <c>database::sql</c> in front of the <c>{</c> of a block.</summary>
internal static class SqlBlockHeader
{
    public const string Keyword = "sql";

    private const SqlDialects Both = SqlDialects.PostgreSql | SqlDialects.Sqlite;

    public static SqlDialects? Named(string name) =>
        DatabaseName.Named(name) is { } database ? DialectOf(database) : null;

    /// <summary>
    /// The databases of the block that a <c>{</c> after these tokens opens, or <see langword="null"/> when it opens none.
    /// <c>sql</c> is the name of an entity or a module where one is named, and begins a block anywhere else: at the start
    /// of a statement, and where the <c>;</c> before it was left out, so that its body is not read as GoodbQL. A block
    /// that names a database before <c>::</c> is one only when there is such a database. A body in the removed form
    /// <c>sql(…)</c> is read all the same, so that the form is the one thing the parser says is wrong there.
    /// </summary>
    public static SqlDialects? DialectsBefore(IReadOnlyList<Token> tokens)
    {
        var keyword = tokens.Count - 1;
        var named = default(SqlDialects);

        if (
            keyword > 1
            && IsKeyword(tokens[keyword])
            && tokens[keyword - 1].Kind == TokenKind.DoubleColon
        )
        {
            return Named(tokens[keyword - 2].Text);
        }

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

        if (keyword < 0 || !IsKeyword(tokens[keyword]))
        {
            return null;
        }

        if (keyword > 0 && PrecedesName(tokens[keyword - 1]))
        {
            return null;
        }

        return named == 0 ? Both : named;
    }

    // A database that has no dialect here fails, instead of being read as another one.
    private static SqlDialects DialectOf(DatabaseName database) =>
        database == DatabaseName.PostgreSql ? SqlDialects.PostgreSql
        : database == DatabaseName.Sqlite ? SqlDialects.Sqlite
        : throw new System.InvalidOperationException($"'{database.Value}' has no dialect.");

    private static bool IsKeyword(Token token) =>
        token is { Kind: TokenKind.Identifier, Text: Keyword };

    // 'entity sql {', 'module sql {' and 'entity app.sql {' name what is called so.
    private static bool PrecedesName(Token token) =>
        token.Kind is TokenKind.Dot or TokenKind.DoubleColon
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
