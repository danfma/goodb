using System.Data.Common;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Compares a column that PostgreSQL computes and keeps (116) with what it makes of the declared one over a temporary copy
/// of the table, as the expressions of an index are compared.
/// </summary>
internal sealed class PostgreSqlComputedColumnLookup(IDbSession session)
{
    private const string Facts =
        "SELECT a.attgenerated::text, pg_catalog.format_type(a.atttypid, a.atttypmod), a.attnotnull, "
        + "coalesce((SELECT pg_catalog.quote_ident(l.collname) FROM pg_catalog.pg_collation l "
        + "WHERE l.oid = a.attcollation), ''), "
        + "coalesce(pg_catalog.pg_get_expr(d.adbin, d.adrelid), '') "
        + "FROM pg_catalog.pg_attribute a "
        + "JOIN pg_catalog.pg_class c ON c.oid = a.attrelid "
        + "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "LEFT JOIN pg_catalog.pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum "
        + "WHERE a.attnum > 0 AND NOT a.attisdropped ";

    private const string OfTable =
        Facts
        + "AND n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name "
        + "AND a.attname = $3::name";

    private const string OfCopy =
        Facts + "AND n.oid = pg_catalog.pg_my_temp_schema() AND a.attname = $1::name";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    private readonly PostgreSqlTableProbe _probe = new(session);

    public async ValueTask<ComputedColumnFindings> LookForAsync(
        TableRef table,
        ColumnDef column,
        CancellationToken cancellationToken
    )
    {
        var quotedTable = Renderer.QualifyTable(table);
        var findings = new ComputedColumnFindings(quotedTable, Renderer.Quote(column.Name));

        var found = await FoundAsync(
                [table.Schema ?? string.Empty, table.Name, column.Name],
                cancellationToken
            )
            .ConfigureAwait(false);

        if (found is not { IsKept: true })
        {
            return findings with { Differences = [ComputedColumnFindings.NotKept] };
        }

        var answer = await _probe
            .ReadAsync<IReadOnlyList<string>>(
                quotedTable,
                async (copy, token) =>
                    await DifferencesAsync(copy, column, found, token).ConfigureAwait(false),
                cancellationToken
            )
            .ConfigureAwait(false);

        return findings with
        {
            Differences = answer.Read ?? [],
            Unread = answer.Unread,
        };
    }

    private async ValueTask<IReadOnlyList<string>> DifferencesAsync(
        TableRef copy,
        ColumnDef column,
        ComputedColumn found,
        CancellationToken cancellationToken
    )
    {
        var differences = new List<string>();

        var declared = await MadeAsync(copy, x => Renderer.ColumnDefinition(x, null), column)
            .ConfigureAwait(false);

        if (declared.Type != found.Type)
        {
            differences.Add($"its type is {found.Type}, and not {declared.Type}");
        }

        if (declared.IsNotNull != found.IsNotNull)
        {
            differences.Add(found.IsNotNull ? "it is NOT NULL" : "it is not NOT NULL");
        }

        if (declared.Collation != found.Collation)
        {
            differences.Add($"its collation is {found.Collation}, and not {declared.Collation}");
        }

        // What PostgreSQL writes may be written otherwise once it has read it again, as that of an index may. One COALESCE
        // inside another is one chain.
        var isSame =
            declared.Expression == found.Expression
            || (await ReadAgainAsync(declared).ConfigureAwait(false)).Expression
                == (await ReadAgainAsync(found).ConfigureAwait(false)).Expression;

        if (!isSame)
        {
            differences.Add(
                ComputedColumnFindings.OfExpression(found.Expression, declared.Expression)
            );
        }

        return differences;

        ValueTask<ComputedColumn> ReadAgainAsync(ComputedColumn read) =>
            MadeAsync(
                copy,
                x =>
                    $"{Renderer.Quote(x.Name)} {read.Type} GENERATED ALWAYS AS ({CoalesceText.Joined(read.Expression, DatabaseName.PostgreSql)}) STORED",
                column
            );

        async ValueTask<ComputedColumn> MadeAsync(
            TableRef into,
            Func<ColumnDef, string> definition,
            ColumnDef made
        )
        {
            var name = $"goodb_c_{Guid.NewGuid().ToString("N")[..16]}";

            await _probe
                .ExecuteAsync(
                    $"ALTER TABLE {Renderer.QualifyTable(into)} ADD COLUMN {definition(made with { Name = name })}",
                    cancellationToken
                )
                .ConfigureAwait(false);

            return (await FoundInCopyAsync(name, cancellationToken).ConfigureAwait(false))!;
        }
    }

    private ValueTask<ComputedColumn?> FoundInCopyAsync(
        string column,
        CancellationToken cancellationToken
    ) => FirstAsync(OfCopy, [column], cancellationToken);

    private ValueTask<ComputedColumn?> FoundAsync(
        string[] names,
        CancellationToken cancellationToken
    ) => FirstAsync(OfTable, names, cancellationToken);

    private async ValueTask<ComputedColumn?> FirstAsync(
        string sql,
        string[] names,
        CancellationToken cancellationToken
    )
    {
        var statement = new SqlStatement(
            sql,
            writer =>
            {
                for (var i = 0; i < names.Length; i++)
                {
                    writer.Write(i + 1, names[i]);
                }
            }
        );

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static x => new ComputedColumn(
                x.GetValue<string>(0) == "s",
                x.GetValue<string>(1),
                x.GetValue<bool>(2),
                x.GetValue<string>(3),
                x.GetValue<string>(4)
            ),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            return row;
        }

        return null;
    }

    /// <summary>A column as the catalog has it.</summary>
    private sealed record ComputedColumn(
        bool IsKept,
        string Type,
        bool IsNotNull,
        string Collation,
        string Expression
    );
}
