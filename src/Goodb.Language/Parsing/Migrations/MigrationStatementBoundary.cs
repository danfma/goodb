using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>
/// Single source of truth for <c>.goml</c> migration statement keywords, <c>database::sql { … }</c> blocks, and
/// recovery boundaries (031, 090).
/// </summary>
internal sealed class MigrationStatementBoundary : IStatementBoundary
{
    private MigrationStatementBoundary() { }

    public static MigrationStatementBoundary Instance { get; } = new();

    /// <inheritdoc />
    public bool ReadsSqlBodies => true;

    /// <inheritdoc />
    public bool StartsItem(IReadOnlyList<Token> tokens, int index) =>
        tokens[index].Kind == TokenKind.Identifier
        && (IsStatementWord(tokens[index].Text) || StartsDatabaseSql(tokens, index));

    /// <inheritdoc />
    public bool StartsStatement(IReadOnlyList<Token> tokens, int index) =>
        StartsBoundary(tokens, index, exclusiveOnly: false);

    /// <inheritdoc />
    public bool StartsStatement(IReadOnlyList<Token> tokens, int index, out int nextIndex)
    {
        if (StartsBoundary(tokens, index, exclusiveOnly: false))
        {
            nextIndex = index;

            return true;
        }

        nextIndex = index + 1;

        return false;
    }

    /// <summary>
    /// Whether a top-level migration statement that cannot be a member change inside <c>alter entity { … }</c> starts
    /// at <paramref name="index"/> (090).
    /// </summary>
    public static bool StartsExclusiveTopLevel(IReadOnlyList<Token> tokens, int index) =>
        StartsBoundary(tokens, index, exclusiveOnly: true);

    private static bool StartsBoundary(IReadOnlyList<Token> tokens, int index, bool exclusiveOnly)
    {
        var first = At(tokens, index, 0);
        var second = At(tokens, index, 1);

        if (first.Kind != TokenKind.Identifier || second.Kind == TokenKind.Colon)
        {
            return false;
        }

        if (first.Text == "todo")
        {
            return second.Kind is TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile
                || (
                    ItemEnd.IsNewLine(first, second)
                    && second.Kind == TokenKind.Identifier
                    && (IsStatementWord(second.Text) || StartsDatabaseSql(tokens, index + 1))
                );
        }

        if (first.Text is "declare" or "run" or SqlBlockHeader.Keyword)
        {
            return second.Kind == TokenKind.LeftBrace;
        }

        if (second.Kind == TokenKind.DoubleColon)
        {
            return StartsDatabaseSql(tokens, index);
        }

        if (ItemEnd.IsNewLine(first, second))
        {
            return false;
        }

        if (second.Kind == TokenKind.Parameter)
        {
            return exclusiveOnly
                ? first.Text is "create" or "external"
                : first.Text is "create" or "external" or "adopt" or "alter";
        }

        return second.Kind == TokenKind.Identifier
            && (exclusiveOnly ? IsExclusiveHeaderKeyword(first.Text) : IsHeaderKeyword(first.Text));
    }

    private static bool StartsDatabaseSql(IReadOnlyList<Token> tokens, int index) =>
        At(tokens, index, 0).Kind == TokenKind.Identifier
        && At(tokens, index, 1).Kind == TokenKind.DoubleColon
        && DatabaseName.Named(At(tokens, index, 0).Text) is not null
        && At(tokens, index, 2) is { Kind: TokenKind.Identifier, Text: SqlBlockHeader.Keyword }
        && At(tokens, index, 3).Kind == TokenKind.LeftBrace;

    private static bool IsStatementWord(string word) =>
        word is "declare" or SqlBlockHeader.Keyword or "todo" || IsHeaderKeyword(word);

    private static bool IsHeaderKeyword(string word) =>
        IsExclusiveHeaderKeyword(word)
        || word is "adopt" or "alter" or "rename" or "keep" or "restore" or "drop";

    private static bool IsExclusiveHeaderKeyword(string word) =>
        word is "module" or "create" or "external" or "insert" or "update" or "delete" or "without";

    private static Token At(IReadOnlyList<Token> tokens, int index, int offset) =>
        tokens[System.Math.Min(index + offset, tokens.Count - 1)];
}
