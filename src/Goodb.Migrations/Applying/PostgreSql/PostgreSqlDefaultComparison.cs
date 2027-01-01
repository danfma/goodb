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
/// own, so constants and the clock are compared by what the column would hold, and the call of a function by what PostgreSQL
/// writes of both. A function that may do something is never called.
/// </summary>
internal sealed class PostgreSqlDefaultComparison(IDbSession session)
{
    private const string DefaultInCopy =
        "SELECT pg_catalog.pg_get_expr(d.adbin, d.adrelid) FROM pg_catalog.pg_attrdef d "
        + "JOIN pg_catalog.pg_class c ON c.oid = d.adrelid "
        + "WHERE c.relnamespace = pg_catalog.pg_my_temp_schema() AND c.relname = $1::name";

    // What may stand before a parenthesis in a default that is computed here: the clock, and types with a size.
    private static readonly HashSet<string> Computable = new(StringComparer.OrdinalIgnoreCase)
    {
        "now",
        "transaction_timestamp",
        "numeric",
        "character",
        "varying",
        "bpchar",
        "time",
        "timestamp",
        "interval",
        "bit",
    };

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private readonly PostgreSqlTableProbe _probe = new(session);

    /// <param name="declared">The default of the migrations.</param>
    /// <param name="actual">That of the table, as PostgreSQL writes it.</param>
    /// <param name="type">The type of the column.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<DefaultComparison> CompareAsync(
        ExpectedDefault declared,
        string actual,
        string type,
        CancellationToken cancellationToken
    )
    {
        if (string.Equals(actual, declared.Sql, StringComparison.Ordinal))
        {
            return DefaultComparison.Of(true);
        }

        if (declared.IsCall)
        {
            return await CompareAsWrittenAsync(declared, actual, cancellationToken)
                .ConfigureAwait(false);
        }

        return IsComputable(actual)
            ? await CompareValuesAsync(declared, actual, type, cancellationToken)
                .ConfigureAwait(false)
            : DefaultComparison.Of(false);
    }

    private static bool IsComputable(string sql)
    {
        var pieces = WrittenPieces.PiecesOf(sql, DatabaseName.PostgreSql);

        return !pieces.Where((x, i) => IsCallOfAnother(pieces, x, i)).Any();
    }

    private static bool IsCallOfAnother(List<WrittenPiece> pieces, WrittenPiece piece, int at)
    {
        if (piece.Kind is not (SqlPieceKind.Word or SqlPieceKind.QuotedName))
        {
            return false;
        }

        var next = WrittenPieces.NextOf(pieces, at);

        return next < pieces.Count && pieces[next].Text == "(" && !Computable.Contains(piece.Text);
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

        var answer = session.QueryAsync(
            new AdmittedStatement(new SqlStatement($"SELECT coalesce({isSame}, false)")),
            static x => x.GetValue<bool>(0),
            cancellationToken
        );

        var same = false;

        try
        {
            await foreach (var row in answer.ConfigureAwait(false))
            {
                same = row;
            }
        }
        catch (DbException failure)
        {
            return DefaultComparison.NotCompared(failure.Message);
        }

        return DefaultComparison.Of(same);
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
        await _probe
            .ExecuteAsync(
                $"ALTER TABLE {Renderer.QualifyTable(copy)} ALTER COLUMN {Renderer.Quote(declared.Column.Name)} "
                    + $"SET DEFAULT {declared.Sql}",
                cancellationToken
            )
            .ConfigureAwait(false);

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
}
