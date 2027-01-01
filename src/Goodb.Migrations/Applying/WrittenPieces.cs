using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The pieces of a text of SQL, and where a call and its arguments are among them. What is quoted or a comment is one
/// piece, and the pieces together are the text.
/// </summary>
internal static class WrittenPieces
{
    public static List<WrittenPiece> Unwrapped(List<WrittenPiece> pieces)
    {
        var inside = pieces;

        while (inside is [{ Text: "(" }, ..] && ClosingOf(inside, 0) == inside.Count - 1)
        {
            inside = Trimmed(inside.GetRange(1, inside.Count - 2));
        }

        return inside;
    }

    public static List<WrittenPiece> Trimmed(List<WrittenPiece> pieces)
    {
        var start = pieces.FindIndex(x => x.Kind != SqlPieceKind.Blank);
        var end = pieces.FindLastIndex(x => x.Kind != SqlPieceKind.Blank);

        return start < 0 ? [] : pieces.GetRange(start, end - start + 1);
    }

    public static List<string> Arguments(string inside, DatabaseName database)
    {
        var arguments = new List<string>();
        var pieces = PiecesOf(inside, database);
        var (depth, start) = (0, 0);

        for (var i = 0; i < pieces.Count; i++)
        {
            depth += DepthOf(pieces[i]);

            if (depth == 0 && pieces[i].Text == ",")
            {
                arguments.Add(Join(pieces, start, i));
                start = i + 1;
            }
        }

        arguments.Add(Join(pieces, start, pieces.Count));

        return arguments;
    }

    public static WrittenCall? WholeCallOf(List<WrittenPiece> pieces, string word) =>
        pieces.Count > 0 && CallAt(pieces, 0, word) is { } call && call.Close == pieces.Count - 1
            ? call
            : null;

    public static WrittenCall? CallAt(List<WrittenPiece> pieces, int at, string word)
    {
        if (!pieces[at].Is(word))
        {
            return null;
        }

        var open = NextOf(pieces, at);

        return
            open < pieces.Count && pieces[open].Text == "(" && ClosingOf(pieces, open) is { } close
            ? new WrittenCall(open, close)
            : null;
    }

    public static int? ClosingOf(List<WrittenPiece> pieces, int open)
    {
        var depth = 0;

        for (var i = open; i < pieces.Count; i++)
        {
            depth += DepthOf(pieces[i]);

            if (depth == 0)
            {
                return i;
            }
        }

        return null;
    }

    public static int DepthOf(WrittenPiece piece) =>
        piece.Text == "(" ? 1
        : piece.Text == ")" ? -1
        : 0;

    public static int NextOf(List<WrittenPiece> pieces, int at)
    {
        var next = at + 1;

        while (next < pieces.Count && pieces[next].Kind == SqlPieceKind.Blank)
        {
            next++;
        }

        return next;
    }

    public static int PreviousOf(List<WrittenPiece> pieces, int at)
    {
        var previous = at - 1;

        while (previous >= 0 && pieces[previous].Kind == SqlPieceKind.Blank)
        {
            previous--;
        }

        return previous;
    }

    public static string Join(List<WrittenPiece> pieces, int from, int to) =>
        string.Concat(pieces.Skip(from).Take(to - from).Select(x => x.Text));

    public static List<WrittenPiece> PiecesOf(string sql, DatabaseName database)
    {
        var pieces = new List<WrittenPiece>();
        var at = 0;

        while (at < sql.Length)
        {
            var piece = SqlPieces.At(sql, at, database);

            pieces.Add(new WrittenPiece(piece.Kind, sql[at..piece.End]));
            at = piece.End;
        }

        return pieces;
    }
}

/// <summary>One piece of SQL as it is written.</summary>
internal readonly record struct WrittenPiece(SqlPieceKind Kind, string Text)
{
    /// <summary>Whether it is this word, in any case and not quoted.</summary>
    public bool Is(string word) =>
        Kind == SqlPieceKind.Word && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The places of the parentheses of a call.</summary>
internal readonly record struct WrittenCall(int Open, int Close);
