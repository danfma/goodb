using System.Collections.Generic;

namespace Goodb.SourceGeneration.Parsing.Migrations;

/// <summary>
/// Where a statement of a <c>.goml</c> file starts, by the words of <see cref="MigrationWords"/>, and a
/// <c>database::sql { … }</c> block (031, 090).
/// </summary>
internal sealed class MigrationStatementBoundary : IStatementBoundary
{
    private MigrationStatementBoundary() { }

    public static MigrationStatementBoundary Instance { get; } = new();

    /// <inheritdoc />
    public bool ReadsSqlBodies => true;

    /// <inheritdoc />
    public bool StartsItem(IReadOnlyList<Token> tokens, int index) =>
        MigrationWords.Of(tokens[index]) is { IsStatement: true }
        || StartsDatabaseSql(tokens, index);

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

        var word = MigrationWords.Of(first);

        if (word is { StandsAlone: true })
        {
            return second.Kind is TokenKind.Semicolon or TokenKind.RightBrace or TokenKind.EndOfFile
                || (ItemEnd.IsNewLine(first, second) && Instance.StartsItem(tokens, index + 1));
        }

        if (word is { OpensBlock: true })
        {
            return second.Kind == TokenKind.LeftBrace;
        }

        if (second.Kind == TokenKind.DoubleColon)
        {
            return StartsDatabaseSql(tokens, index);
        }

        if (word is not { IsStatement: true } || (exclusiveOnly && word.IsChange))
        {
            return false;
        }

        return !ItemEnd.IsNewLine(first, second)
            && (
                second.Kind == TokenKind.Identifier
                || (second.Kind == TokenKind.Parameter && word.TakesAnnotations)
            );
    }

    private static bool StartsDatabaseSql(IReadOnlyList<Token> tokens, int index) =>
        At(tokens, index, 0).Kind == TokenKind.Identifier
        && At(tokens, index, 1).Kind == TokenKind.DoubleColon
        && DatabaseName.Named(At(tokens, index, 0).Text) is not null
        && At(tokens, index, 2) is { Kind: TokenKind.Identifier, Text: SqlBlockHeader.Keyword }
        && At(tokens, index, 3).Kind == TokenKind.LeftBrace;

    private static Token At(IReadOnlyList<Token> tokens, int index, int offset) =>
        tokens[System.Math.Min(index + offset, tokens.Count - 1)];
}
