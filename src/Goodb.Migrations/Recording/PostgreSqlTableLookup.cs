using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Translation;

namespace Goodb.Migrations.Recording;

/// <summary>What a database has of a table that a baseline records as made.</summary>
/// <param name="Missing">The table, or its columns, that are not there.</param>
/// <param name="Notes">What is not there, or is still there, and does not stop a baseline.</param>
internal sealed record TableFindings(IReadOnlyList<string> Missing, IReadOnlyList<string> Notes);

/// <summary>
/// Looks in a PostgreSQL database for the tables of a replayed schema (031, "baseline"). Names are compared exactly, as
/// the generated SQL quotes them, and cut to 63 bytes, as PostgreSQL cuts them. Types are not compared.
/// </summary>
internal sealed class PostgreSqlTableLookup(IDbSession session)
{
    private const string OfTable =
        "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace "
        + "WHERE n.nspname = coalesce(nullif($1, '')::name, current_schema()) AND c.relname = $2::name ";

    private const string Table =
        "SELECT c.relname::text FROM pg_catalog.pg_class c "
        + OfTable
        + "AND c.relkind IN ('r', 'p', 'f')";

    private const string Column =
        "SELECT a.attname::text FROM pg_catalog.pg_attribute a "
        + "JOIN pg_catalog.pg_class c ON c.oid = a.attrelid "
        + OfTable
        + "AND a.attname = $3::name AND a.attnum > 0 AND NOT a.attisdropped";

    private const string Constraint =
        "SELECT k.conname::text FROM pg_catalog.pg_constraint k "
        + "JOIN pg_catalog.pg_class c ON c.oid = k.conrelid "
        + OfTable
        + "AND k.conname = $3::name";

    private const string ForeignKeyOver =
        "SELECT k.conname::text FROM pg_catalog.pg_constraint k "
        + "JOIN pg_catalog.pg_class c ON c.oid = k.conrelid "
        + "JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = ANY (k.conkey) "
        + OfTable
        + "AND k.contype = 'f' AND a.attname = $3::name";

    /// <param name="table">A table of the replayed state.</param>
    /// <param name="isLive">Whether its entity is in the schema, and not kept.</param>
    /// <param name="keptColumns">The names of its columns that are kept.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async ValueTask<TableFindings> LookForAsync(
        PhysicalTable table,
        bool isLive,
        IReadOnlySet<string> keptColumns,
        CancellationToken cancellationToken
    )
    {
        var missing = new List<string>();
        var notes = new List<string>();
        var schema = table.Table.Schema ?? string.Empty;
        var name = table.Table.Name;
        var qualified = $"\"{schema}\".\"{name}\"";

        var there = await FoundAsync(Table, [schema, name], cancellationToken)
            .ConfigureAwait(false);

        if (there.Count == 0)
        {
            (isLive ? missing : notes).Add(
                isLive ? $"table {qualified}" : $"The kept table {qualified} is not there."
            );

            return new TableFindings(missing, notes);
        }

        foreach (var (_, column, _) in table.Columns)
        {
            var isKept = !isLive || keptColumns.Contains(column.Name);
            string[] names = [schema, name, column.Name];
            var found = await FoundAsync(Column, names, cancellationToken).ConfigureAwait(false);

            if (found.Count == 0 && isKept)
            {
                notes.Add($"The kept column \"{column.Name}\" of {qualified} is not there.");
            }
            else if (found.Count == 0)
            {
                missing.Add($"column \"{column.Name}\" of {qualified}");
            }
            else if (isKept)
            {
                var keys = await FoundAsync(ForeignKeyOver, names, cancellationToken)
                    .ConfigureAwait(false);

                notes.AddRange(
                    keys.Select(x =>
                        $"The foreign key \"{x}\" is still on the kept column \"{column.Name}\" of {qualified}: "
                        + $"nothing removes it but 'remove constraint \"{x}\"' in a new migration."
                    )
                );
            }
        }

        var constraints = isLive
            ? table
                .Constraints.Select(x => x.Name)
                .Concat(table.ForeignKeys.Select(x => x.Definition.Name))
            : [];

        foreach (var constraint in constraints)
        {
            string[] names = [schema, name, constraint];

            var found = await FoundAsync(Constraint, names, cancellationToken)
                .ConfigureAwait(false);

            if (found.Count == 0)
            {
                notes.Add($"No constraint of {qualified} has the name \"{constraint}\".");
            }
        }

        return new TableFindings(missing, notes);
    }

    private async ValueTask<IReadOnlyList<string>> FoundAsync(
        string sql,
        string[] names,
        CancellationToken cancellationToken
    )
    {
        var statement = new PreparedStatement(
            sql,
            writer =>
            {
                for (var i = 0; i < names.Length; i++)
                {
                    writer.Write(i + 1, names[i]);
                }
            }
        );

        var found = new List<string>();

        var rows = session.QueryAsync(
            statement,
            static reader => reader.GetValue<string>(0),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            found.Add(row);
        }

        return found;
    }
}
