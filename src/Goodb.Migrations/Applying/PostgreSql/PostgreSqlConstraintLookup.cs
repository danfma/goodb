using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;
using SqlStatement = Goodb.Abstractions.Querying.SqlStatement;

namespace Goodb.Migrations.Applying.PostgreSql;

/// <summary>
/// Looks in the PostgreSQL catalog for all constraints and foreign keys of every live table in a single query, and with
/// them for the unique indexes of a table that is to have a unique constraint, and for what holds its name. A table that
/// the database does not hold is left out of the comparison.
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
        + "coalesce(current_schema()::text, ''), c.oid IS NOT NULL, coalesce(k.condeferred, false), "
        + "coalesce(k.condeferrable, false), coalesce(k.confupdtype::text, ''), "
        + "coalesce(k.confmatchtype::text = 'f', false), "
        + PostgreSqlRelationRow.Columns
        + " "
        + "FROM unnest($1::text[], $2::text[]) WITH ORDINALITY AS t(schema_name, table_name, ord) "
        + "LEFT JOIN pg_catalog.pg_namespace n "
        + "ON n.nspname = coalesce(nullif(t.schema_name, '')::name, current_schema()) "
        + "LEFT JOIN pg_catalog.pg_class c "
        + "ON c.relnamespace = n.oid AND c.relname = t.table_name::name AND c.relkind IN ('r', 'p', 'f') "
        // Each row is of a constraint or of a relation.
        + "LEFT JOIN LATERAL (SELECT tk.oid, NULL::oid FROM pg_catalog.pg_constraint tk "
        + "WHERE tk.conrelid = c.oid AND tk.contype IN ('p', 'u', 'c', 'f') UNION ALL "
        + PostgreSqlRelationRow.OfTable
        + ") AS f(constraint_oid, relation_oid) ON true "
        + "LEFT JOIN pg_catalog.pg_constraint k ON k.oid = f.constraint_oid "
        + "LEFT JOIN pg_catalog.pg_class rc ON rc.oid = k.confrelid "
        + "LEFT JOIN pg_catalog.pg_namespace rn ON rn.oid = rc.relnamespace "
        + PostgreSqlRelationRow.Joins
        + "ORDER BY t.ord, k.conname, x.relname";

    // Where the columns of 'PostgreSqlRelationRow' begin.
    private const int FirstOfRelation = 16;

    /// <inheritdoc/>
    public async ValueTask<ConstraintCatalogReview> ReviewAsync(
        IReadOnlyList<PhysicalTable> tables,
        CancellationToken cancellationToken
    )
    {
        var relevant = tables
            .Where(x =>
                PostgreSqlConstraintDialect.ExpectedOf(x).Count > 0 || x.ForeignKeys.Count > 0
            )
            .ToList();

        if (relevant.Count == 0)
        {
            return ConstraintCatalogReview.Empty;
        }

        var (inspected, currentSchema) = await FetchAllAsync(relevant, cancellationToken)
            .ConfigureAwait(false);

        return ConstraintAgreement.Compare(
            inspected,
            new PostgreSqlConstraintDialect(currentSchema)
        );
    }

    private async ValueTask<(List<InspectedTable> Inspected, string CurrentSchema)> FetchAllAsync(
        List<PhysicalTable> tables,
        CancellationToken cancellationToken
    )
    {
        var schemas = tables.Select(x => x.Table.Schema ?? string.Empty).ToArray();
        var names = tables.Select(x => x.Table.Name).ToArray();

        var uniques = tables
            .SelectMany(
                (x, i) =>
                    PostgreSqlConstraintDialect
                        .ExpectedOf(x)
                        .Where(y => y.Kind == ConstraintIrKind.Unique)
                        .Select(y => (Name: ConstraintNames.AsStored(y.Name), Ordinal: i + 1))
            )
            .ToList();

        var statement = new SqlStatement(
            AllTableConstraints,
            writer =>
            {
                writer.WriteArray(1, schemas);
                writer.WriteArray(2, names);
                writer.WriteArray(3, uniques.Select(x => x.Name).ToArray());
                writer.WriteArray(4, uniques.Select(x => x.Ordinal).ToArray());
            }
        );

        // Stays null for a table that is not there: it has no constraint to compare.
        var builders = new TableAccumulator?[tables.Count];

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
                reader.GetValue<string>(10),
                reader.GetValue<bool>(11),
                reader.GetValue<bool>(12),
                reader.GetValue<bool>(13),
                reader.GetValue<string>(14),
                reader.GetValue<bool>(15),
                PostgreSqlRelationRow.Read(reader, FirstOfRelation)
            ),
            cancellationToken
        );

        await foreach (var row in rows.ConfigureAwait(false))
        {
            currentSchema = row.CurrentSchema;

            if (!row.IsTableFound)
            {
                continue;
            }

            var builder = builders[row.Ordinal - 1] ??= new TableAccumulator();

            builder.Add(row);
        }

        var inspected = new List<InspectedTable>(tables.Count);

        for (var i = 0; i < tables.Count; i++)
        {
            if (builders[i] is { } builder)
            {
                inspected.Add(new InspectedTable(tables[i], builder.Build()));
            }
        }

        return (inspected, currentSchema);
    }

    private static DatabaseReferentialAction ActionFromCode(string code) =>
        code switch
        {
            "c" => DatabaseReferentialAction.Cascade,
            "n" => DatabaseReferentialAction.SetNull,
            "d" => DatabaseReferentialAction.SetDefault,
            "r" => DatabaseReferentialAction.Restrict,
            _ => DatabaseReferentialAction.NoAction,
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
        string CurrentSchema,
        bool IsTableFound,
        bool IsDeferred,
        bool IsDeferrable,
        string UpdateRuleCode,
        bool IsMatchFull,
        FoundNamedRelation? Relation
    );

    private sealed class TableAccumulator
    {
        private readonly List<FoundKeyConstraint> _uniques = [];
        private readonly List<FoundCheck> _checks = [];
        private readonly List<FoundForeignKey> _foreignKeys = [];
        private readonly List<FoundNamedRelation> _relations = [];
        private FoundKeyConstraint? _primaryKey;

        public void Add(CatalogRow row)
        {
            if (row.Relation is { } relation)
            {
                _relations.Add(relation);

                return;
            }

            switch (row.Kind)
            {
                case "p":
                    _primaryKey = new FoundKeyConstraint(
                        row.Name,
                        SplitColumns(row.Columns),
                        row.IsValid
                    )
                    {
                        IsDeferrable = row.IsDeferrable,
                    };

                    break;
                case "u":
                    _uniques.Add(
                        new FoundKeyConstraint(row.Name, SplitColumns(row.Columns), row.IsValid)
                        {
                            IsDeferrable = row.IsDeferrable,
                        }
                    );

                    break;
                case "c":
                    _checks.Add(
                        new FoundCheck(row.Name, row.IsValid)
                        {
                            Columns = SplitColumns(row.Columns),
                        }
                    );

                    break;
                case "f":
                    _foreignKeys.Add(
                        new FoundForeignKey(
                            row.Name,
                            new TableRef(row.ReferencedSchema, row.ReferencedTable),
                            PairColumns(row.Columns, row.ReferencedColumns),
                            ActionFromCode(row.DeleteRuleCode),
                            PostgreSqlSetNullColumns.Parse(row.Definition),
                            row.IsValid
                        )
                        {
                            CheckTime = row.IsDeferred
                                ? ForeignKeyCheckTime.Commit
                                : ForeignKeyCheckTime.Statement,
                            IsDeferrable = row.IsDeferrable,
                            UpdateAction = ActionFromCode(row.UpdateRuleCode),
                            IsMatchFull = row.IsMatchFull,
                        }
                    );

                    break;
            }
        }

        public FoundTableConstraints Build() =>
            new(_primaryKey, _uniques, _checks, _foreignKeys) { Relations = _relations };
    }
}
