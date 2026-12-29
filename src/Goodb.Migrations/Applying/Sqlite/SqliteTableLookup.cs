using Goodb.Abstractions.Providers;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>
/// Looks in a SQLite database for the tables of a replayed schema (031, "baseline"). Names are compared as SQLite
/// compares them; types are not compared, and of the constraints a check alone by its name.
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
                $"The constraints of {quoted} were not compared: its statement holds {string.Join("; ", real.Unknown)}."
            );
        }
        else if (isLive)
        {
            notes.AddRange(ConstraintsLacking(real, declared, quoted));
        }

        return new TableFindings(missing, notes);
    }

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
                    ? $"{quoted} has a '@policy', which SQLite cannot hold: the program refuses to run over it."
                    : null,
            }
        );
    }

    /// <inheritdoc/>
    public async ValueTask<ForeignKeyFindings> ForeignKeysOfAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var name = SqliteRenderer.TableName(table.Table);
        var quoted = Renderer.Quote(name);

        var rows = await _catalog
            .RowsAsync(
                "SELECT f.id, f.\"table\", f.\"from\", "
                    + "coalesce(f.\"to\", (SELECT name FROM pragma_table_info(f.\"table\", 'main') "
                    + "WHERE pk = f.seq + 1), 'rowid'), f.on_delete "
                    + "FROM pragma_foreign_key_list(@p1, 'main') f ORDER BY f.id, f.seq",
                static x =>
                    (
                        Id: x.GetValue<long>(0),
                        Target: x.GetValue<string>(1),
                        From: x.GetValue<string>(2),
                        To: x.GetValue<string>(3),
                        Action: x.GetValue<string>(4)
                    ),
                cancellationToken,
                name
            )
            .ConfigureAwait(false);

        var actual = rows.GroupBy(x => x.Id)
            .Select(g =>
                (
                    Target: g.First().Target,
                    Action: g.First().Action,
                    Columns: (IReadOnlyList<ForeignKeyColumn>)
                        [.. g.Select(x => new ForeignKeyColumn(x.From, x.To))]
                )
            )
            .ToList();

        var mismatched = new List<string>();
        var warnings = new List<string>();

        foreach (var expected in table.ForeignKeys)
        {
            var definition = expected.Definition;
            var targetName = SqliteRenderer.TableName(definition.References);

            var candidates = actual
                .Where(x =>
                    SqliteNameComparer.Instance.Equals(x.Target, targetName)
                    && ForeignKeyReview.ColumnsMatch(
                        definition.Columns,
                        x.Columns,
                        SqliteNameComparer.Instance
                    )
                )
                .ToList();

            var matched = candidates.FirstOrDefault(x =>
                ForeignKeyReview.RuleMatches(definition, x.Action, [], SqliteNameComparer.Instance)
            );

            if (matched.Columns is null)
            {
                matched = candidates.FirstOrDefault();
            }

            var cols = string.Join(", ", definition.Columns.Select(x => $"\"{x.Column}\""));
            var target = Renderer.Quote(targetName);

            if (definition.DeleteRule != ForeignKeyDeleteRule.None)
            {
                var expectedClause = ForeignKeyReview.ExpectedAction(definition);

                if (matched.Columns is null)
                {
                    mismatched.Add(
                        $"{quoted} has no foreign key over {cols} to {target} with {expectedClause}."
                    );
                }
                else if (
                    !ForeignKeyReview.RuleMatches(
                        definition,
                        matched.Action,
                        [],
                        SqliteNameComparer.Instance
                    )
                )
                {
                    var actualClause = ForeignKeyReview.ActualAction(matched.Action, []);

                    mismatched.Add(
                        $"{quoted} foreign key over {cols} to {target} has {actualClause}, "
                            + $"and the schema declares {expectedClause}."
                    );
                }
            }
            else if (
                matched.Columns is not null
                && !string.Equals(matched.Action, "NO ACTION", StringComparison.OrdinalIgnoreCase)
            )
            {
                var actualClause = ForeignKeyReview.ActualAction(matched.Action, []);

                warnings.Add(
                    $"{quoted} foreign key over {cols} to {target} has {actualClause}, "
                        + "which the schema does not declare."
                );
            }
        }

        return new ForeignKeyFindings(quoted, mismatched, warnings);
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<string>> DifferencesOfExternalAsync(
        PhysicalTable table,
        CancellationToken cancellationToken
    )
    {
        var name = SqliteRenderer.TableName(table.Table);
        var quoted = Renderer.Quote(name);
        var entity = table.Declared.Entity;

        var there = (
            await _catalog.DeclaredColumnsAsync(name, cancellationToken).ConfigureAwait(false)
        ).ToDictionary(x => x.Name, SqliteNameComparer.Instance);

        // A table has a column at least.
        if (there.Count == 0)
        {
            return [$"table {quoted}, of the external entity {entity}"];
        }

        return
        [
            .. table
                .Columns.Select(x => DifferenceOf(x.Definition, there, quoted))
                .OfType<string>()
                .Select(x => $"{x} (external entity {entity})"),
        ];
    }

    private static string? DifferenceOf(
        ColumnDef column,
        Dictionary<string, SqliteDeclaredColumn> there,
        string table
    )
    {
        var name = $"column \"{column.Name}\" of {table}";

        if (!there.TryGetValue(column.Name, out var found))
        {
            return name;
        }

        var declared = Renderer.TypeName(column.DslType);

        if (SqliteAffinities.Of(found.Type) != SqliteAffinities.Of(declared))
        {
            return $"{name} is {found.Type}, and the declared type is {declared}";
        }

        var isLeftToTheDatabase =
            column.IsGenerated || Renderer.ColumnDefaultOf(column) is not null;

        return !isLeftToTheDatabase || found.IsFilled
            ? null
            : $"{name} has no default, and the declaration says it has one";
    }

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

    private static List<string> ConstraintsLacking(
        SqliteTableDefinition real,
        SqliteTableDefinition declared,
        string table
    )
    {
        var there = real.Rules.Select(x => x.Says).ToList();

        return declared
            .Rules.Where(x => !there.Remove(x.Says))
            .Select(x =>
                x.Kind == SqliteRuleKind.Check
                    ? $"No check of {table} is \"{x.Name}\" and says what the files say."
                    : $"No constraint of {table} is as the files declare \"{x.Name}\": {x.Says}."
            )
            .ToList();
    }
}
