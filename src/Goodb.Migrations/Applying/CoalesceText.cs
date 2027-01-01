using System.Text;
using Goodb.SourceGeneration.Parsing;
using static Goodb.Migrations.Applying.WrittenPieces;

namespace Goodb.Migrations.Applying;

/// <summary>
/// SQL in which a <c>COALESCE</c> that is a value of another one is part of it. Before #409 Goodb wrote a chain of
/// <c>??</c> as one inside another, and both give the same value, so whoever compares the SQL of a database with that of
/// the migrations compares these texts. A conversion of the inner one is a conversion of each of its values.
/// </summary>
/// <remarks>It is for a comparison, and is never run to change a database.</remarks>
internal static class CoalesceText
{
    private const string Word = "COALESCE";

    // Goodb writes a conversion to one of these as a CAST, and to another type after the value, as '::type'.
    private static readonly string[] TypesOfNumbers =
    [
        "smallint",
        "integer",
        "bigint",
        "real",
        "double precision",
        "numeric",
    ];

    /// <summary>The text itself where no <c>COALESCE</c> is inside another, and no literal is converted twice.</summary>
    public static string Joined(string sql, DatabaseName database)
    {
        var joined = HasTwo(sql) ? Rewritten(sql, database) : sql;

        return
            database == DatabaseName.PostgreSql
            && joined.Contains("::text", StringComparison.OrdinalIgnoreCase)
            ? WithLiteralsConvertedOnce(joined, database)
            : joined;
    }

    private static bool HasTwo(string sql)
    {
        var first = sql.IndexOf(Word, StringComparison.OrdinalIgnoreCase);

        return first >= 0
            && sql.IndexOf(Word, first + Word.Length, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // 'x'::text::varchar, or ('x'::text)::varchar as PostgreSQL writes it, is 'x'::varchar: a query says that a literal is a
    // text before it converts it, and a check does not.
    private static string WithLiteralsConvertedOnce(string sql, DatabaseName database)
    {
        var pieces = PiecesOf(sql, database);
        var written = new StringBuilder(sql.Length);
        var at = 0;

        while (at < pieces.Count)
        {
            var isInParentheses =
                pieces[at].Text == "("
                && !IsAfterAName(pieces, at)
                && IsTextLiteral(pieces, at + 1)
                && at + 5 < pieces.Count
                && pieces[at + 5].Text == ")";

            var literal = isInParentheses ? at + 1 : at;
            var end = isInParentheses ? at + 6 : at + 4;

            if (IsTextLiteral(pieces, literal) && IsConversion(pieces, end))
            {
                written.Append(pieces[literal].Text);
                at = end;
            }
            else
            {
                written.Append(
                    pieces[at].Kind == SqlPieceKind.DollarQuoted
                        ? InsideDollars(pieces[at].Text, database)
                        : pieces[at].Text
                );

                at++;
            }
        }

        return written.ToString();
    }

    // The parenthesis is then that of a call.
    private static bool IsAfterAName(List<WrittenPiece> pieces, int at) =>
        PreviousOf(pieces, at) is var previous and >= 0
        && pieces[previous].Kind is (SqlPieceKind.Word or SqlPieceKind.QuotedName);

    private static bool IsTextLiteral(List<WrittenPiece> pieces, int at) =>
        at + 3 < pieces.Count
        && pieces[at].Kind == SqlPieceKind.String
        && IsConversion(pieces, at + 1)
        && pieces[at + 3].Is("text");

    private static bool IsConversion(List<WrittenPiece> pieces, int at) =>
        at + 1 < pieces.Count && pieces[at].Text == ":" && pieces[at + 1].Text == ":";

    private static string Rewritten(string sql, DatabaseName database)
    {
        var pieces = PiecesOf(sql, database);
        var written = new StringBuilder(sql.Length);
        var at = 0;

        while (at < pieces.Count)
        {
            var piece = pieces[at];

            if (CallAt(pieces, at, Word) is { } call)
            {
                // SQLite has one type of a REAL, and another conversion to it changes nothing.
                var castTo =
                    database == DatabaseName.Sqlite ? CastAround(pieces, at, call.Close) : null;

                written
                    .Append(piece.Text)
                    .Append(Join(pieces, at + 1, call.Open))
                    .Append('(')
                    .AppendJoin(
                        ',',
                        ValuesOf(Join(pieces, call.Open + 1, call.Close), castTo, database)
                    )
                    .Append(')');

                at = call.Close + 1;

                continue;
            }

            // The body of a block, as the one that makes an index that is not there.
            written.Append(
                piece.Kind == SqlPieceKind.DollarQuoted
                    ? InsideDollars(piece.Text, database)
                    : piece.Text
            );

            at++;
        }

        return written.ToString();
    }

    private static string InsideDollars(string text, DatabaseName database)
    {
        var tag = text[..(text.IndexOf('$', 1) + 1)];

        return text.Length < 2 * tag.Length || !text.EndsWith(tag, StringComparison.Ordinal)
            ? text
            : tag + Joined(text[tag.Length..^tag.Length], database) + tag;
    }

    // The values between the parentheses of one COALESCE, each with its blanks.
    private static IEnumerable<string> ValuesOf(
        string inside,
        string? castTo,
        DatabaseName database
    )
    {
        foreach (var argument in Arguments(inside, database))
        {
            var value = Rewritten(argument, database);
            var inner = InnerValuesOf(value.Trim(), castTo, database);

            if (inner is null)
            {
                yield return value;

                continue;
            }

            var (before, after) = (
                value[..(value.Length - value.TrimStart().Length)],
                value[value.TrimEnd().Length..]
            );

            for (var i = 0; i < inner.Count; i++)
            {
                var start = i == 0 ? before + inner[i].TrimStart() : inner[i];

                yield return i == inner.Count - 1 ? start.TrimEnd() + after : start;
            }
        }
    }

    // Null for what is no COALESCE, by itself, in parentheses or under a conversion.
    private static IReadOnlyList<string>? InnerValuesOf(
        string value,
        string? castTo,
        DatabaseName database
    )
    {
        var pieces = Unwrapped(PiecesOf(value, database));

        if (WholeCallOf(pieces, Word) is { } call)
        {
            return Arguments(Join(pieces, call.Open + 1, call.Close), database);
        }

        if (ConversionOf(pieces) is not { } conversion)
        {
            return null;
        }

        if (InnerValuesOf(conversion.Value, castTo: null, database) is not { } values)
        {
            return null;
        }

        return string.Equals(conversion.Type, castTo, StringComparison.OrdinalIgnoreCase)
            ? values
            : [.. values.Select(x => Converted(x, conversion.Type, database))];
    }

    private static string Converted(string value, string type, DatabaseName database)
    {
        var bare = value.Trim();
        var blanks = value[..(value.Length - value.TrimStart().Length)];
        var after = value[value.TrimEnd().Length..];

        if (
            database == DatabaseName.Sqlite
            || TypesOfNumbers.Contains(type, StringComparer.OrdinalIgnoreCase)
        )
        {
            return $"{blanks}CAST({bare} AS {type}){after}";
        }

        var pieces = PiecesOf(bare, database);

        // As PostgreSqlColumnCasts writes them: a literal alone takes the type of the values beside it.
        var converted = pieces switch
        {
            [{ Kind: SqlPieceKind.String }] => bare,
            _ when IsTextLiteral(pieces, 0) && pieces.Count == 4 => $"{bare}::{type}",
            _ when pieces.All(IsOfAName) => $"{bare}::{type}",
            _ => $"CAST({bare} AS {type})",
        };

        return blanks + converted + after;
    }

    // 'CAST(value AS type)' or, of PostgreSQL, '(value)::type'.
    private static (string Value, string Type)? ConversionOf(List<WrittenPiece> pieces)
    {
        if (WholeCallOf(pieces, "CAST") is { } cast)
        {
            var depth = 0;

            for (var i = cast.Open + 1; i < cast.Close; i++)
            {
                depth += DepthOf(pieces[i]);

                if (depth == 0 && pieces[i].Is("AS"))
                {
                    return (
                        Join(pieces, cast.Open + 1, i).Trim(),
                        Join(pieces, i + 1, cast.Close).Trim()
                    );
                }
            }

            return null;
        }

        if (pieces.Count == 0 || pieces[0].Text != "(" || ClosingOf(pieces, 0) is not { } close)
        {
            return null;
        }

        var isConversion =
            close + 3 < pieces.Count
            && pieces[close + 1].Text == ":"
            && pieces[close + 2].Text == ":"
            && pieces.Skip(close + 3).All(IsOfAType);

        return isConversion
            ? (Join(pieces, 1, close).Trim(), Join(pieces, close + 3, pieces.Count).Trim())
            : null;
    }

    private static bool IsOfAName(WrittenPiece piece) =>
        piece.Kind is SqlPieceKind.Word or SqlPieceKind.QuotedName || piece.Text == ".";

    private static bool IsOfAType(WrittenPiece piece) =>
        piece.Kind
            is SqlPieceKind.Word
                or SqlPieceKind.QuotedName
                or SqlPieceKind.Number
                or SqlPieceKind.Blank
        || piece.Text is "." or "(" or ")" or ",";

    // The type of 'CAST(COALESCE(…) AS type)', to which its values need no conversion of their own.
    private static string? CastAround(List<WrittenPiece> pieces, int start, int close)
    {
        var before = PreviousOf(pieces, start);
        var after = NextOf(pieces, close);

        if (
            before < 1
            || pieces[before].Text != "("
            || !pieces[Math.Max(PreviousOf(pieces, before), 0)].Is("CAST")
            || after >= pieces.Count
            || !pieces[after].Is("AS")
            || ClosingOf(pieces, before) is not { } end
        )
        {
            return null;
        }

        return Join(pieces, after + 1, end).Trim();
    }
}
