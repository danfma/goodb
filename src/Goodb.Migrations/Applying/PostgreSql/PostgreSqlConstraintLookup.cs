using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Looks in the PostgreSQL catalog for all constraints and foreign keys of every live table in a single query.
/// </summary>
internal sealed class PostgreSqlConstraintLookup(IDbSession session) : IConstraintLookup
{
    private const string AllTableConstraints =
        "SELECT t.ord::integer, coalesce(k.conname::text, ''), coalesce(k.contype::text, ''), "
        + "coalesce(k.convalidated, true), "
        + "coalesce((SELECT string_agg(a.attname::text, E'\\x1f' ORDER BY u.ord) "
        + "FROM unnest(k.conkey) WITH ORDINALITY AS u(attnum, ord) "
        + "JOIN pg_catalog.pg_attribute a ON a.attrelid = c.oid AND a.attnum = u.attnum), ''), "
        + "coalesce(rn.nspname::text, ''), coalesce(rc.relname::text, ''), "
        + "coalesce((SELECT string_agg(a.attname::text, E'\\x1f' ORDER BY u.ord) "
        + "FROM unnest(k.confkey) WITH ORDINALITY AS u(attnum, ord) "
        + "JOIN pg_catalog.pg_attribute a ON a.attrelid = k.confrelid AND a.attnum = u.attnum), ''), "
        + "coalesce(k.confdeltype::text, ''), "
        + "CASE WHEN k.contype = 'f' THEN pg_catalog.pg_get_constraintdef(k.oid) ELSE '' END, "
        + "coalesce(current_schema()::text, '') "
        + "FROM unnest($1::text[], $2::text[]) WITH ORDINALITY AS t(schema_name, table_name, ord) "
        + "LEFT JOIN pg_catalog.pg_namespace n "
        + "ON n.nspname = coalesce(nullif(t.schema_name, '')::name, current_schema()) "
        + "LEFT JOIN pg_catalog.pg_class c "
        + "ON c.relnamespace = n.oid AND c.relname = t.table_name::name AND c.relkind IN ('r', 'p', 'f') "
        + "LEFT JOIN pg_catalog.pg_constraint k "
        + "ON k.conrelid = c.oid AND k.contype IN ('p', 'u', 'c', 'f') "
        + "LEFT JOIN pg_catalog.pg_class rc ON rc.oid = k.confrelid "
        + "LEFT JOIN pg_catalog.pg_namespace rn ON rn.oid = rc.relnamespace "
        + "ORDER BY t.ord, k.conname";

    private static readonly PostgreSqlRenderer Renderer = PostgreSqlRenderer.Instance;

    /// <inheritdoc/>
    public async ValueTask<ConstraintCatalogReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        CancellationToken cancellationToken
    )
    {
        var relevant = tables
            .Where(x => ExpectedConstraintsOf(x).Count > 0 || x.ForeignKeys.Count > 0)
            .ToList();

        if (relevant.Count == 0)
        {
            return ConstraintCatalogReview.Empty;
        }

        var (actualByTable, currentSchema) = await FetchAllAsync(relevant, cancellationToken)
            .ConfigureAwait(false);

        var dialect = new ConstraintDialect(
            StringComparer.Ordinal,
            ConstraintNames.AsStored,
            Renderer.QualifyTable,
            expected => NormalizeTarget(expected, currentSchema),
            ExpectedConstraintsOf,
            ConstraintRemedy,
            ForeignKeyRemedy,
            ValidateRemedy
        );

        return ConstraintAgreement.Compare(relevant, actualByTable, dialect);
    }

    private async ValueTask<(
        IReadOnlyList<FoundTableConstraints> Tables,
        string CurrentSchema
    )> FetchAllAsync(List<PhysicalTable> tables, CancellationToken cancellationToken)
    {
        var schemas = tables.Select(x => x.Table.Schema ?? string.Empty).ToArray();
        var names = tables.Select(x => x.Table.Name).ToArray();

        var statement = new PreparedStatement(
            AllTableConstraints,
            writer =>
            {
                writer.WriteArray(1, schemas);
                writer.WriteArray(2, names);
            }
        );

        var builders = new TableAccumulator[tables.Count];

        for (var i = 0; i < builders.Length; i++)
        {
            builders[i] = new TableAccumulator();
        }

        var currentSchema = string.Empty;

        var rows = session.QueryAsync(
            new AdmittedStatement(statement),
            static reader => new CatalogRow(
                reader.GetValue<int>(0),
                reader.GetValue<string>(1),
                reader.GetValue<string>(2),
                reader.GetValue<bool>(3),
                reader.GetValue<string>(4),
                reader.GetValue<string>(5),
                reader.GetValue<string>(6),
                reader.GetValue<string>(7),
                reader.GetValue<string>(8),
                reader.GetValue<string>(9),
                reader.GetValue<string>(10)
            ),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            currentSchema = row.CurrentSchema;

            if (row.Kind.Length == 0)
            {
                continue;
            }

            builders[row.Ordinal - 1].Add(row);
        }

        return ([.. builders.Select(x => x.Build())], currentSchema);
    }

    private static IReadOnlyList<ConstraintDef> ExpectedConstraintsOf(PhysicalTable table) =>
        [
            .. PostgreSqlTranslation
                .Instance.ConstraintsKept(table)
                .Where(x => Renderer.ConstraintDefinition(x).Length > 0),
        ];

    private static TableRef NormalizeTarget(TableRef expected, string currentSchema)
    {
        var schema = string.IsNullOrEmpty(expected.Schema) ? currentSchema : expected.Schema;

        return new TableRef(
            ConstraintNames.AsStored(schema),
            ConstraintNames.AsStored(expected.Name)
        );
    }

    private static string ConstraintRemedy(TableRef table, ConstraintDef constraint) =>
        $"Run: ALTER TABLE {Renderer.QualifyTable(table)} ADD {Renderer.ConstraintDefinition(constraint)};";

    private static string ForeignKeyRemedy(
        TableRef table,
        ForeignKeyDef definition,
        FoundForeignKey? existing
    )
    {
        var qualified = Renderer.QualifyTable(table);
        var added = Renderer.ForeignKeyDefinition(definition);

        return existing?.Name is { } name
            ? $"Run: ALTER TABLE {qualified} DROP CONSTRAINT {Renderer.Quote(name)}, ADD {added};"
            : $"Run: ALTER TABLE {qualified} ADD {added};";
    }

    private static string ValidateRemedy(TableRef table, string name) =>
        $"Run: ALTER TABLE {Renderer.QualifyTable(table)} VALIDATE CONSTRAINT {Renderer.Quote(name)};";

    private static DatabaseDeleteAction DeleteActionFromCode(string code) =>
        code switch
        {
            "c" => DatabaseDeleteAction.Cascade,
            "n" => DatabaseDeleteAction.SetNull,
            "d" => DatabaseDeleteAction.SetDefault,
            "r" => DatabaseDeleteAction.Restrict,
            _ => DatabaseDeleteAction.NoAction,
        };

    private static string[] SplitColumns(string raw) => raw.Length == 0 ? [] : raw.Split('\x1f');

    private static List<ForeignKeyColumn> PairColumns(string local, string referenced)
    {
        if (local.Length == 0 || referenced.Length == 0)
        {
            return [];
        }

        var from = local.Split('\x1f');
        var to = referenced.Split('\x1f');

        return [.. from.Zip(to, static (c, r) => new ForeignKeyColumn(c, r))];
    }

    private readonly record struct CatalogRow(
        int Ordinal,
        string Name,
        string Kind,
        bool IsValid,
        string Columns,
        string ReferencedSchema,
        string ReferencedTable,
        string ReferencedColumns,
        string DeleteRuleCode,
        string Definition,
        string CurrentSchema
    );

    private sealed class TableAccumulator
    {
        private readonly List<FoundKeyConstraint> _uniques = [];
        private readonly List<FoundCheck> _checks = [];
        private readonly List<FoundForeignKey> _foreignKeys = [];
        private FoundKeyConstraint? _primaryKey;

        public void Add(CatalogRow row)
        {
            switch (row.Kind)
            {
                case "p":
                    _primaryKey = new FoundKeyConstraint(
                        row.Name,
                        SplitColumns(row.Columns),
                        row.IsValid
                    );
                    break;
                case "u":
                    _uniques.Add(
                        new FoundKeyConstraint(row.Name, SplitColumns(row.Columns), row.IsValid)
                    );
                    break;
                case "c":
                    _checks.Add(new FoundCheck(row.Name, row.IsValid));
                    break;
                case "f":
                    _foreignKeys.Add(
                        new FoundForeignKey(
                            row.Name,
                            new TableRef(row.ReferencedSchema, row.ReferencedTable),
                            PairColumns(row.Columns, row.ReferencedColumns),
                            DeleteActionFromCode(row.DeleteRuleCode),
                            PostgreSqlSetNullColumns.Parse(row.Definition),
                            row.IsValid
                        )
                    );
                    break;
            }
        }

        public FoundTableConstraints Build() => new(_primaryKey, _uniques, _checks, _foreignKeys);
    }
}
