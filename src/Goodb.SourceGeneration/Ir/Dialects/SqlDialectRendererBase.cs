using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Goodb.SourceGeneration.Ir.Dialects;

/// <summary>
/// Shared statement-rendering for SQL dialects: walks the neutral <see cref="SqlStatement"/> IR and defers
/// every lexical choice to the dialect primitives (<see cref="Quote"/>, <see cref="Placeholder"/>,
/// <see cref="ParameterCast"/>, <see cref="NativeFunc"/>, <see cref="MapOperator"/>, <see cref="TypeName"/>,
/// <see cref="QualifyTable"/>). Concrete dialects override only what differs (005 D1).
/// </summary>
internal abstract class SqlDialectRendererBase : ISqlDialectRenderer
{
    public abstract string EnumMember { get; }

    public abstract bool RendersCreateSchema { get; }

    /// <summary>
    /// Whether the foreign keys are declared in <c>CREATE TABLE</c>, for a dialect that accepts a reference to a
    /// table that does not exist yet and cannot add one later. Otherwise they are added after every table exists.
    /// </summary>
    protected abstract bool DeclaresForeignKeysInTable { get; }

    public abstract string Quote(string identifier);

    public abstract string TypeName(string dslType);

    public abstract string DynamicPlaceholderExpr(string indexExpr);

    /// <summary>The positional placeholder for a one-based parameter index (e.g. <c>$1</c> or <c>?</c>).</summary>
    protected abstract string Placeholder(int index);

    public abstract string ParameterCast(string dslType);

    /// <summary>
    /// What follows a column of this type where it is compared or sorted, for a dialect whose storage type does not
    /// order its values (default: nothing).
    /// </summary>
    public virtual string Collation(string? dslType) => string.Empty;

    /// <summary>
    /// The query that returns a row when a table exists; empty for a dialect that declares foreign keys in
    /// <c>CREATE TABLE</c>, which never asks.
    /// </summary>
    protected abstract string RenderTableExists(TableExistsStatement exists);

    /// <summary>Spells out a native function call (e.g. <c>now</c> → <c>now()</c>).</summary>
    protected abstract string NativeFunc(string func);

    /// <summary>Remaps a canonical SQL operator where this dialect differs (default: identity).</summary>
    protected virtual string MapOperator(string op) => op;

    /// <summary>Renders what a collection puts in the select list: exactly one entry per column (018).</summary>
    protected abstract IReadOnlyList<string> RenderCollection(CollectionItem collection);

    public virtual string QualifyTable(string? schema, string name) =>
        schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);

    public string Render(SqlStatement statement) =>
        statement switch
        {
            InsertStatement insert => RenderInsert(insert),
            SelectStatement select => RenderSelect(select),
            JoinedSelectStatement joined => RenderJoinedSelect(joined),
            DeleteStatement delete => RenderDelete(delete),
            UpdateStatement update => RenderUpdate(update),
            CreateSchemaStatement createSchema => RendersCreateSchema
                ? "CREATE SCHEMA IF NOT EXISTS " + Quote(createSchema.Schema)
                : string.Empty,
            CreateTableStatement createTable => RenderCreateTable(createTable),
            AddForeignKeysStatement add => RenderAddForeignKeys(add),
            TableExistsStatement exists => RenderTableExists(exists),
            _ => throw new System.NotSupportedException(
                $"Unknown statement: {statement.GetType().Name}"
            ),
        };

    protected string RenderValue(SqlValue value) =>
        value switch
        {
            ParamValue p => Placeholder(p.Index)
                + (p.DslType is null ? string.Empty : ParameterCast(p.DslType)),
            NativeValue n => NativeFunc(n.Func),
            _ => throw new System.NotSupportedException($"Unknown value: {value.GetType().Name}"),
        };

    private string RenderInsert(InsertStatement insert)
    {
        var columns = string.Join(", ", insert.Columns.Select(Quote));
        var values = string.Join(", ", insert.Values.Select(RenderValue));
        var sql =
            $"INSERT INTO {QualifyTable(insert.Table.Schema, insert.Table.Name)} ({columns}) VALUES ({values})";
        if (insert.Returning is { Count: > 0 })
        {
            sql += " RETURNING " + string.Join(", ", insert.Returning.Select(Quote));
        }

        return sql;
    }

    private string RenderCreateTable(CreateTableStatement createTable)
    {
        var parts = new List<string>();
        foreach (var c in createTable.Columns)
        {
            var col = Quote(c.Name) + " " + TypeName(c.DslType);
            if (c.NotNull)
            {
                col += " NOT NULL";
            }

            if (c.PrimaryKey)
            {
                col += " PRIMARY KEY";
            }

            if (!string.IsNullOrEmpty(c.Default))
            {
                col += " DEFAULT " + c.Default;
            }

            parts.Add(col);
        }

        // Feature 012: table-level constraints (named UNIQUE / CHECK / composite PRIMARY KEY).
        // Both PostgreSQL and SQLite accept inline named constraints in CREATE TABLE, so the
        // rendering is shared; dialect-specific cases (e.g. regex) are added by overrides later.
        if (createTable.TableConstraints is { Count: > 0 } constraints)
        {
            foreach (var c in constraints)
            {
                var rendered = RenderConstraint(c);
                if (!string.IsNullOrEmpty(rendered))
                {
                    parts.Add(rendered);
                }
            }
        }

        if (DeclaresForeignKeysInTable && createTable.ForeignKeys is { } foreignKeys)
        {
            parts.AddRange(foreignKeys.Select(RenderForeignKey));
        }

        var body = string.Join(", ", parts);
        return $"CREATE TABLE IF NOT EXISTS {QualifyTable(createTable.Table.Schema, createTable.Table.Name)} ({body})";
    }

    private string RenderAddForeignKeys(AddForeignKeysStatement add)
    {
        if (DeclaresForeignKeysInTable || add.ForeignKeys.Count == 0)
        {
            return string.Empty;
        }

        var additions = add.ForeignKeys.Select(x => "ADD " + RenderForeignKey(x));

        return "ALTER TABLE "
            + QualifyTable(add.Table.Schema, add.Table.Name)
            + " "
            + string.Join(", ", additions);
    }

    private string RenderForeignKey(ForeignKeyDef foreignKey) =>
        "CONSTRAINT "
        + Quote(foreignKey.Name)
        + " FOREIGN KEY ("
        + Quote(foreignKey.Column)
        + ") REFERENCES "
        + QualifyTable(foreignKey.References.Schema, foreignKey.References.Name)
        + " ("
        + Quote(foreignKey.ReferencedColumn)
        + ")";

    /// <summary>Renders one table-level constraint. Shared across dialects (named inline constraints).</summary>
    protected virtual string RenderConstraint(ConstraintDef constraint)
    {
        var name = "CONSTRAINT " + Quote(constraint.Name) + " ";
        switch (constraint.Kind)
        {
            case ConstraintIrKind.PrimaryKey:
                return name + "PRIMARY KEY (" + RenderColumnList(constraint.Columns) + ")";
            case ConstraintIrKind.Unique:
                return name + "UNIQUE (" + RenderColumnList(constraint.Columns) + ")";
            case ConstraintIrKind.Check:
                return name + "CHECK (" + constraint.CheckSql + ")";
            case ConstraintIrKind.Regex:
                return RenderRegexConstraint(constraint);
            default:
                return string.Empty;
        }
    }

    /// <summary>
    /// Renders a regex constraint. Default: no DB-level enforcement (returned empty), for dialects
    /// without a native regex operator (e.g. SQLite). PostgreSQL overrides this to a <c>~</c> CHECK.
    /// </summary>
    protected virtual string RenderRegexConstraint(ConstraintDef constraint) => string.Empty;

    private string RenderColumnList(IReadOnlyList<string> columns) =>
        string.Join(", ", columns.Select(Quote));

    private string RenderSelect(SelectStatement select)
    {
        var sb = new StringBuilder();
        sb.Append("SELECT ").Append(string.Join(", ", select.Columns.Select(Quote)));
        sb.Append(" FROM ").Append(QualifyTable(select.Table.Schema, select.Table.Name));
        AppendWhere(sb, select.Where);

        if (select.OrderBy.Count > 0)
        {
            sb.Append(" ORDER BY ");
            sb.Append(
                string.Join(
                    ", ",
                    select.OrderBy.Select(o =>
                        Quote(o.Column) + Collation(o.DslType) + (o.Descending ? " DESC" : " ASC")
                    )
                )
            );
        }

        AppendLimit(sb, "LIMIT", select.Limit);
        AppendLimit(sb, "OFFSET", select.Offset);
        return sb.ToString();
    }

    // 009 P-B: a relational SELECT with aliased FROM, JOINs, and qualified-column expressions.
    private string RenderJoinedSelect(JoinedSelectStatement select)
    {
        var sb = new StringBuilder();
        sb.Append("SELECT ").Append(string.Join(", ", select.Items.SelectMany(RenderSelectItem)));
        AppendSource(sb, select.From, select.Joins);
        AppendCollections(sb, select.Items);
        AppendWhere(sb, select.Where);

        if (select.OrderBy.Count > 0)
        {
            sb.Append(" ORDER BY ");
            sb.Append(
                string.Join(
                    ", ",
                    select.OrderBy.Select(o =>
                        RenderExpr(o.Expr)
                        + Collation(TypeOf(o.Expr))
                        + (o.Descending ? " DESC" : " ASC")
                    )
                )
            );
        }

        AppendLimit(sb, "LIMIT", select.Limit);
        AppendLimit(sb, "OFFSET", select.Offset);
        return sb.ToString();
    }

    /// <summary>Adds what the selected collections need in the FROM clause, if the dialect fetches them there.</summary>
    protected virtual void AppendCollections(StringBuilder sb, IReadOnlyList<SqlSelectItem> items)
    {
        // A dialect that fetches collections in the select list needs nothing here.
    }

    protected void AppendSource(StringBuilder sb, FromItem from, IReadOnlyList<SqlJoin> joins)
    {
        sb.Append(" FROM ").Append(RenderFromItem(from));

        foreach (var join in joins)
        {
            sb.Append(join.Kind == JoinKind.Left ? " LEFT JOIN " : " INNER JOIN ")
                .Append(RenderFromItem(join.Target))
                .Append(" ON ")
                .Append(RenderExpr(join.On));
        }
    }

    protected void AppendWhere(StringBuilder sb, IReadOnlyList<SqlExpr> where)
    {
        if (where.Count > 0)
        {
            sb.Append(" WHERE ").Append(string.Join(" AND ", where.Select(RenderExpr)));
        }
    }

    private string RenderFromItem(FromItem from) =>
        QualifyTable(from.Table.Schema, from.Table.Name) + " " + Quote(from.Alias);

    private IReadOnlyList<string> RenderSelectItem(SqlSelectItem item) =>
        item switch
        {
            ExpressionItem { Alias: null } x => [RenderExpr(x.Expr)],
            ExpressionItem x => [RenderExpr(x.Expr) + " AS " + Quote(x.Alias!)],
            CollectionItem x => RenderCollectionInItsOrdinals(x),
            _ => throw new System.NotSupportedException(
                $"Unknown select item: {item.GetType().Name}"
            ),
        };

    // One entry more or less would shift the ordinal of every member after the collection.
    private IReadOnlyList<string> RenderCollectionInItsOrdinals(CollectionItem collection)
    {
        var entries = RenderCollection(collection);

        return entries.Count == collection.Columns.Count
            ? entries
            : throw new System.InvalidOperationException(
                $"{EnumMember} rendered {entries.Count} select entries for a collection of {collection.Columns.Count} columns."
            );
    }

    protected string RenderExpr(SqlExpr expr) =>
        expr switch
        {
            ColumnExpr c => Quote(c.Alias) + "." + Quote(c.Column),
            ParamExpr p => Placeholder(p.Index) + ParameterCast(p.DslType),
            BinaryExpr b => RenderExpr(b.Left)
                + Collation(TypeOf(b.Left) ?? TypeOf(b.Right))
                + " "
                + MapOperator(b.Operator)
                + " "
                + RenderExpr(b.Right),
            _ => throw new System.NotSupportedException(
                $"Unknown expression: {expr.GetType().Name}"
            ),
        };

    private static string? TypeOf(SqlExpr expr) =>
        expr switch
        {
            ColumnExpr c => c.DslType,
            ParamExpr p => p.DslType,
            _ => null,
        };

    private string RenderDelete(DeleteStatement delete)
    {
        var sb = new StringBuilder();
        sb.Append("DELETE FROM ").Append(QualifyTable(delete.Table.Schema, delete.Table.Name));
        AppendWhere(sb, delete.Where);
        AppendReturning(sb, delete.Returning);
        return sb.ToString();
    }

    private string RenderUpdate(UpdateStatement update)
    {
        var sb = new StringBuilder();
        sb.Append("UPDATE ")
            .Append(QualifyTable(update.Table.Schema, update.Table.Name))
            .Append(" SET ");
        sb.Append(
            string.Join(
                ", ",
                update.Assignments.Select(a => Quote(a.Column) + " = " + RenderValue(a.Value))
            )
        );
        AppendWhere(sb, update.Where);
        AppendReturning(sb, update.Returning);
        return sb.ToString();
    }

    private void AppendReturning(StringBuilder sb, IReadOnlyList<string>? columns)
    {
        if (columns is null || columns.Count == 0)
        {
            return;
        }

        sb.Append(" RETURNING ").Append(string.Join(", ", columns.Select(Quote)));
    }

    private void AppendWhere(StringBuilder sb, IReadOnlyList<SqlCondition> where)
    {
        if (where.Count == 0)
        {
            return;
        }

        sb.Append(" WHERE ");
        sb.Append(
            string.Join(
                " AND ",
                where.Select(c =>
                    $"{Quote(c.Column)}{Collation(c.DslType)} {MapOperator(c.Operator)} {Placeholder(c.ParameterIndex)}{ParameterCast(c.DslType)}"
                )
            )
        );
    }

    private void AppendLimit(StringBuilder sb, string keyword, SqlLimit? limit)
    {
        if (limit is null)
        {
            return;
        }

        sb.Append(' ').Append(keyword).Append(' ');
        sb.Append(
            limit.IsParameter
                ? Placeholder(limit.ParameterIndex)
                : limit.Literal.ToString(CultureInfo.InvariantCulture)
        );
    }
}
