using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Tells whether two defaults of one column give it the same value (125). PostgreSQL writes a default back in words of its
/// own, so constants and the clock are compared by their value, and anything else by what PostgreSQL writes of both. Nothing that
/// somebody may have defined, as a function, an operator or a type, is ever run: values are read and compared with
/// <c>search_path</c> set to <c>pg_catalog</c> (and <c>pg_temp</c> after it) for that transaction, so user schemas are never searched.
/// </summary>
internal sealed class PostgreSqlDefaultComparison(IDbSession session)
{
    private const string DefaultInCopy =
        "SELECT pg_catalog.pg_get_expr(d.adbin, d.adrelid) FROM pg_catalog.pg_attrdef d "
        + "JOIN pg_catalog.pg_class c ON c.oid = d.adrelid "
        + "WHERE c.relnamespace = pg_catalog.pg_my_temp_schema() AND c.relname = $1::name";

    // The words of a constant and of the clock. A name of a schema or in quotes is none of them.
    private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        "null",
        "true",
        "false",
        "array",
        "current_timestamp",
        "text",
        "character",
        "bpchar",
        "smallint",
        "integer",
        "bigint",
        "real",
        "numeric",
        "boolean",
        "json",
        "jsonb",
        "uuid",
        "bytea",
        "date",
        "time",
        "timestamp",
        "interval",
    };

    // The words of a type of several, which alone may name a type that somebody defined.
    private static readonly (string First, string Second)[] Pairs =
    [
        ("character", "varying"),
        ("double", "precision"),
        ("with", "time"),
        ("without", "time"),
        ("time", "zone"),
    ];

    private static readonly HashSet<string> Clock = new(StringComparer.OrdinalIgnoreCase)
    {
        "now",
        "transaction_timestamp",
    };

    private static readonly HashSet<string> Sized = new(StringComparer.OrdinalIgnoreCase)
    {
        "numeric",
        "character",
        "varying",
        "time",
        "timestamp",
    };

    /// <summary>Keeps user schemas and temporary objects ahead of built-ins out of resolution for one transaction.</summary>
    internal const string BuiltInSearchPath = "SET LOCAL search_path = pg_catalog, pg_temp";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private readonly PostgreSqlTableProbe _probe = new(session);

    /// <param name="declared">The default of the migrations.</param>
    /// <param name="actual">That of the table, as PostgreSQL writes it.</param>
    /// <param name="builtInType">The type of the column, without a size, or empty for one that PostgreSQL does not bring.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<DefaultComparison> CompareAsync(
        ExpectedDefault declared,
        string actual,
        string builtInType,
        CancellationToken cancellationToken
    )
    {
        if (string.Equals(actual, declared.Sql, StringComparison.Ordinal))
        {
            return DefaultComparison.Of(true);
        }

        var isComputed =
            !declared.IsCall
            && builtInType.Length > 0
            && IsComputable(actual)
            && IsComputable(declared.Sql);

        return isComputed
            ? await CompareValuesAsync(declared, actual, builtInType, cancellationToken)
                .ConfigureAwait(false)
            : await CompareAsWrittenAsync(declared, actual, cancellationToken)
                .ConfigureAwait(false);
    }

    private async ValueTask<DefaultComparison> CompareValuesAsync(
        ExpectedDefault declared,
        string actual,
        string type,
        CancellationToken cancellationToken
    )
    {
        var (one, other) = ($"(({actual})::{type})", $"(({declared.Sql})::{type})");

        // The same number may be written with more zeros.
        var isSame =
            declared.Column.DslType == GoodbType.Decimal
                ? $"{one}::numeric = {other}::numeric"
                : $"{one}::text = {other}::text";

        try
        {
            await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbException failure)
        {
            return DefaultComparison.NotCompared(failure.Message);
        }

        try
        {
            await session
                .ExecuteAsync(
                    new AdmittedStatement(new SqlStatement(BuiltInSearchPath)),
                    cancellationToken
                )
                .ConfigureAwait(false);

            return DefaultComparison.Of(
                await HoldsAsync(isSame, cancellationToken).ConfigureAwait(false)
            );
        }
        catch (DbException failure)
        {
            return DefaultComparison.NotCompared(failure.Message);
        }
        finally
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask<bool> HoldsAsync(string condition, CancellationToken cancellationToken)
    {
        var answer = session.QueryAsync(
            new AdmittedStatement(new SqlStatement($"SELECT coalesce({condition}, false)")),
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        var holds = false;

        await foreach (var row in answer.ConfigureAwait(false))
        {
            holds = row;
        }

        return holds;
    }

    private async ValueTask<DefaultComparison> CompareAsWrittenAsync(
        ExpectedDefault declared,
        string actual,
        CancellationToken cancellationToken
    )
    {
        var answer = await _probe
            .ReadAsync(
                Renderer.QualifyTable(declared.Table),
                (copy, token) => WrittenInCopyAsync(copy, declared, token),
                cancellationToken
            )
            .ConfigureAwait(false);

        return answer.Read is { } written
            ? DefaultComparison.Of(string.Equals(written, actual, StringComparison.Ordinal))
            : DefaultComparison.NotCompared(answer.Unread!);
    }

    // The copy has no default but this one.
    private async ValueTask<string> WrittenInCopyAsync(
        TableRef copy,
        ExpectedDefault declared,
        CancellationToken cancellationToken
    )
    {
        var usesBuiltInOnly = !declared.IsCall && IsComputable(declared.Sql);

        if (usesBuiltInOnly)
        {
            await _probe.ExecuteAsync(BuiltInSearchPath, cancellationToken).ConfigureAwait(false);
        }

        await _probe
            .ExecuteAsync(
                $"ALTER TABLE {Renderer.QualifyTable(copy)} ALTER COLUMN {Renderer.Quote(declared.Column.Name)} "
                    + $"SET DEFAULT {declared.Sql}",
                cancellationToken
            )
            .ConfigureAwait(false);

        if (!usesBuiltInOnly)
        {
            await _probe.ExecuteAsync(BuiltInSearchPath, cancellationToken).ConfigureAwait(false);
        }

        return await _probe
                .FirstAsync(
                    DefaultInCopy,
                    copy.Name,
                    static x => x.GetValue<string>(0),
                    cancellationToken
                )
                .ConfigureAwait(false)
            ?? string.Empty;
    }

    private static bool IsComputable(string sql)
    {
        var raw = WrittenPieces.PiecesOf(sql, DatabaseName.PostgreSql);
        var pieces = new List<AdjacentPiece>(raw.Count);

        for (var i = 0; i < raw.Count; i++)
        {
            if (raw[i].Kind == SqlPieceKind.Blank)
            {
                continue;
            }

            pieces.Add(
                new AdjacentPiece(
                    raw[i],
                    TouchesPrevious: i > 0 && raw[i - 1].Kind != SqlPieceKind.Blank,
                    TouchesNext: i + 1 < raw.Count && raw[i + 1].Kind != SqlPieceKind.Blank
                )
            );
        }

        return !pieces.Where((x, i) => !IsOfAConstant(pieces, x, i)).Any();
    }

    private static bool IsOfAConstant(List<AdjacentPiece> pieces, AdjacentPiece current, int at)
    {
        var piece = current.Piece;
        var previous = at > 0 ? pieces[at - 1].Piece : default;
        var next = at + 1 < pieces.Count ? pieces[at + 1].Piece : default;
        var afterNext = at + 2 < pieces.Count ? pieces[at + 2].Piece : default;

        return piece.Kind switch
        {
            SqlPieceKind.String or SqlPieceKind.Number => true,
            SqlPieceKind.Symbol => piece.Text is "(" or ")" or "[" or "]" or "," or ":"
                || next.Kind == SqlPieceKind.Number
                    && (
                        piece.Text == "." && previous.Kind == SqlPieceKind.Number
                        // A sign. Between two values it is an operator, which somebody may have defined.
                        || piece.Text == "-" && previous.Text is null or "(" or "[" or ","
                        // The sign of an exponent, as in 1E-05 or 1E+20, with no blanks around it.
                        || piece.Text is "-" or "+"
                            && current.TouchesPrevious
                            && current.TouchesNext
                            && IsExponentPrefix(previous)
                            && IsDigits(next)
                    ),
            SqlPieceKind.Word when next.Text == "(" => Clock.Contains(piece.Text)
                && afterNext.Text == ")"
                || Sized.Contains(piece.Text)
                    && (previous.Kind == SqlPieceKind.Word || previous.Text == ":")
                    && afterNext.Kind == SqlPieceKind.Number,
            SqlPieceKind.Word => Words.Contains(piece.Text)
                || Pairs.Any(x =>
                    previous.Is(x.First) && piece.Is(x.Second)
                    || piece.Is(x.First) && next.Is(x.Second)
                ),
            _ => false,
        };
    }

    private static bool IsExponentPrefix(WrittenPiece piece) =>
        piece.Kind == SqlPieceKind.Number
        && piece.Text.Length >= 2
        && piece.Text[^1] is 'e' or 'E'
        && piece.Text.AsSpan(0, piece.Text.Length - 1).IndexOfAnyExceptInRange('0', '9') < 0;

    private static bool IsDigits(WrittenPiece piece) =>
        piece.Kind == SqlPieceKind.Number
        && piece.Text.Length > 0
        && piece.Text.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0;

    private readonly record struct AdjacentPiece(
        WrittenPiece Piece,
        bool TouchesPrevious,
        bool TouchesNext
    );
}
