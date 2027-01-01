using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>The key of a <c>CREATE INDEX</c> of SQLite, whose expressions only that statement says (101).</summary>
internal static class SqliteIndexKey
{
    /// <summary>
    /// What the index is over, as it is written, one text for each place of its key without its direction; null when the
    /// statement could not be read.
    /// </summary>
    public static IReadOnlyList<string>? Of(string createIndex)
    {
        var parts = new List<string>();
        var (depth, start, end) = (0, 0, 0);
        var isAfterOn = false;

        var at = 0;

        while (at < createIndex.Length)
        {
            var piece = SqlPieces.At(createIndex, at, DatabaseName.Sqlite);
            var text = createIndex[at..piece.End];

            if (piece.Kind is SqlPieceKind.Blank or SqlPieceKind.Comment)
            {
                at = piece.End;

                continue;
            }

            if (depth == 0)
            {
                isAfterOn |= piece.Kind == SqlPieceKind.Word && IsWord(text, "ON");

                if (isAfterOn && text == "(")
                {
                    (depth, start, end) = (1, piece.End, piece.End);
                }
            }
            else if (depth == 1 && text is ("," or ")"))
            {
                parts.Add(createIndex[start..end].Trim());

                if (text == ")")
                {
                    return parts;
                }

                (start, end) = (piece.End, piece.End);
            }
            else
            {
                depth +=
                    text == "(" ? 1
                    : text == ")" ? -1
                    : 0;

                // The direction is the last word of a place, and no part of what it orders.
                var isDirection =
                    piece.Kind == SqlPieceKind.Word
                    && (IsWord(text, "ASC") || IsWord(text, "DESC"));

                if (!isDirection)
                {
                    end = piece.End;
                }
            }

            at = piece.End;
        }

        return null;
    }

    /// <summary>Whether two expressions say one thing; null when one of them could not be read.</summary>
    public static bool? IsSame(string first, string second) =>
        TokensOf(first) is { } ofFirst && TokensOf(second) is { } ofSecond
            ? SqliteExpressionText.Normalize(ofFirst) == SqliteExpressionText.Normalize(ofSecond)
            : null;

    private static List<SqliteToken>? TokensOf(string expression) =>
        SqliteToken.Of(CoalesceText.Joined(expression, DatabaseName.Sqlite));

    private static bool IsWord(string text, string word) =>
        string.Equals(text, word, StringComparison.OrdinalIgnoreCase);
}
