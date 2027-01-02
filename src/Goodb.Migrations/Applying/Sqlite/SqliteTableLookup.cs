using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Looks in a SQLite database for the tables and columns of a replayed schema (031, "baseline"). Names are compared as
/// SQLite compares them; types are not compared. Constraints and foreign keys are compared by
/// <see cref="SqliteConstraintLookup"/>.
/// </summary>
internal sealed class SqliteTableLookup(IDbSession session) : ITableLookup
{
    private static readonly SqliteRenderer Renderer = SqliteRenderer.Instance;

    private readonly SqliteCatalog _catalog = new(session);

    /// <inheritdoc/>
    public async ValueTask<TableFindings> LookForAsync(
        PhysicalTable table,
        bool isLive,
        IReadOnlySet<string> keptColumns,
        CancellationToken cancellationToken
    )
    {
        var name = SqliteRenderer.TableName(table.Table);
        var quoted = Renderer.Quote(name);

        var sql = await _catalog.TableSqlAsync(name, cancellationToken).ConfigureAwait(false);

        if (sql is null)
        {
            return isLive
                ? new TableFindings([$"table {quoted}"], [])
                : new TableFindings([], [$"The kept table {quoted} is not there."]);
        }

        var columns = (
            await _catalog.ColumnsAsync(name, cancellationToken).ConfigureAwait(false)
        ).ToHashSet(SqliteNameComparer.Instance);

        var declared = SqliteTableGuard.Declared(name, SqliteShape.Of(table).Statement);
        var real = SqliteTableDefinition.Of(sql).Against(declared);
        var missing = new List<string>();
        var notes = new List<string>();

        foreach (var column in table.Columns.Select(x => x.Definition))
        {
            var isKept = !isLive || keptColumns.Contains(column.Name);
            var isThere = columns.Contains(column.Name);

            if (!isThere && isKept)
            {
                notes.Add($"The kept column \"{column.Name}\" of {quoted} is not there.");
            }
            else if (!isThere)
            {
                missing.Add($"column \"{column.Name}\" of {quoted}");
            }
            else if (isKept)
            {
                notes.AddRange(ForeignKeysLeft(real, column.Name, quoted));
            }
        }

        if (real.Unknown.Count > 0)
        {
            notes.Add(
                $"A rebuild of {quoted} would be refused because its statement holds clauses that the migrations do not declare (those clauses were not compared): {string.Join("; ", real.Unknown)}."
            );
        }

        return new TableFindings(missing, notes);
    }

    /// <inheritdoc/>
    public async ValueTask<FoundColumns> ColumnsThereAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var name = SqliteRenderer.TableName(table.Table);

        var columns = await _catalog.ColumnsAsync(name, cancellationToken).ConfigureAwait(false);

        // A table has a column at least.
        return new FoundColumns(
            Renderer.Quote(name),
            columns.Count == 0 ? null : columns.ToHashSet(SqliteNameComparer.Instance)
        );
    }

    /// <inheritdoc/>
    public async ValueTask<ComputedColumnFindings> ComputedColumnAsync(
        TableRef table,
        ColumnDef column,
        CancellationToken cancellationToken
    )
    {
        var name = SqliteRenderer.TableName(table);
        var sql = await _catalog.TableSqlAsync(name, cancellationToken).ConfigureAwait(false);

        var declared = SqliteTableGuard
            .Declared(name, new CreateTableStatement(table, [column]))
            .Columns.Single();

        var found = SqliteTableDefinition
            .Of(sql ?? string.Empty)
            .Columns.FirstOrDefault(x => SqliteNameComparer.Instance.Equals(x.Name, declared.Name));

        return new ComputedColumnFindings(Renderer.Quote(name), Renderer.Quote(column.Name))
        {
            Differences = DifferencesBetween(found, declared),
        };
    }

    /// <inheritdoc/>
    /// <remarks>SQLite has no policies.</remarks>
    public ValueTask<bool> HasPolicyAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult(false);

    /// <inheritdoc/>
    /// <remarks>SQLite has no policies: what is of PostgreSQL alone is not looked for.</remarks>
    public ValueTask<PolicyFindings> PoliciesOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var quoted = Renderer.Quote(SqliteRenderer.TableName(table.Table));

        return ValueTask.FromResult(
            new PolicyFindings(quoted)
            {
                Unholdable = table.Declared.Policies.Any(x => x.HoldsEverywhere)
                    ? $"{quoted} has a 'policy', which SQLite cannot hold: the program refuses to run over it."
                    : null,
            }
        );
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<string>> DifferencesOfExternalAsync(
        AskedExternal external,
        CancellationToken cancellationToken
    ) =>
        await _catalog
            .TextsAsync(SqliteExternalQuestion.Of(external), cancellationToken)
            .ConfigureAwait(false);

    // Those that a kept column still has, which nothing removes by itself.
    private static IEnumerable<string> ForeignKeysLeft(
        SqliteTableDefinition real,
        string column,
        string table
    ) =>
        real
            .Rules.Where(x =>
                x.Kind == SqliteRuleKind.ForeignKey
                && x.Columns.Contains(column, SqliteNameComparer.Instance)
            )
            .Select(x =>
                x.Name is { } name
                    ? $"The foreign key \"{name}\" is still on the kept column \"{column}\" of {table}: "
                        + $"nothing removes it but 'remove constraint \"{name}\"' in a new migration."
                    : $"A foreign key without a name is still on the kept column \"{column}\" of {table}: "
                        + "a rebuild of the table by hand removes it."
            );

    private static IReadOnlyList<string> DifferencesBetween(
        SqliteColumnFacts? found,
        SqliteColumnFacts declared
    ) =>
        found?.Computed is null ? [ComputedColumnFindings.NotKept]
        : found != declared
            ?
            [
                $"it is {SqliteTableGuard.Described(found)}, and not {SqliteTableGuard.Described(declared)}",
            ]
        : [];
}
