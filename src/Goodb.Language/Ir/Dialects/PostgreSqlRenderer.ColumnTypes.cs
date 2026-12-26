using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Ir.Dialects;

// What the columns that '@postgres::column_type' typed ask of a statement (044).
internal sealed partial class PostgreSqlRenderer
{
    public override string ColumnTypeName(ColumnDef column) =>
        column.ColumnType?.Sql ?? base.ColumnTypeName(column);

    public override string? ColumnDefaultOf(ColumnDef column) =>
        column.SessionDefault is { } session
            ? PostgreSqlSetting.Default(session, ColumnCast.Of(column.Stored))
        : base.ColumnDefaultOf(column) is { } literal
            ? PostgreSqlColumnCasts.LiteralFor(column.ColumnType, column.DslType, literal)
        : null;

    protected override (string Left, string Right) RenderSides(
        SqlExpr left,
        SqlExpr right,
        GoodbType type,
        bool numbered
    )
    {
        var (one, other) = base.RenderSides(left, right, type, numbered);

        return PostgreSqlColumnCasts.Sides(left, one, right, other);
    }

    // The list travels as one array, of the type of the column.
    protected override string RenderMembership(InListExpr membership, bool numbered)
    {
        if (StoredColumn.Of(membership.Operand) is not { ColumnType: not null } column)
        {
            return base.RenderMembership(membership, numbered);
        }

        var index = membership.List.Index;
        var placeholder = numbered ? Placeholder(index) : Marked(index);

        return RenderExpr(membership.Operand, numbered)
            + (membership.Negated ? " <> ALL(" : " = ANY(")
            + placeholder
            + "::"
            + PostgreSqlColumnCasts.TypeOf(column)
            + "[])";
    }

    protected override string RenderValue(SqlValue value) =>
        value switch
        {
            ParamValue { Cast: { } cast } x => Placeholder(x.Index) + "::" + cast.Sql,
            ComputedValue { Cast: { } cast } x => Stored(x.Expr, cast),
            FilledValue { Cast: { } cast } x => PostgreSqlColumnCasts.LiteralFor(
                cast.Type,
                cast.ValueType,
                base.RenderValue(x)
            ),
            ComputedValue x
                when StoredColumn.Of(x.Expr) is { ColumnType: { } type } source
                    && type.Sql != TypeName(source.ValueType.Name) => PostgreSqlColumnCasts.Cast(
                RenderExpr(x.Expr),
                x.Expr,
                TypeName(source.ValueType.Name)
            ),
            _ => base.RenderValue(value),
        };

    protected override string? RenderRead(string sql, SqlExpr expression)
    {
        if (StoredColumn.Of(expression) is not { ColumnType: { } type } column)
        {
            return null;
        }

        var read = TypeName(column.ValueType.Name);

        return type.Sql == read ? null : PostgreSqlColumnCasts.Cast(sql, expression, read);
    }

    protected override string RenderAsText(SqlExpr expression, bool numbered)
    {
        var sql = RenderExpr(expression, numbered);

        return StoredColumn.Of(expression) is { ColumnType: { IsText: false } }
            ? PostgreSqlColumnCasts.Cast(sql, expression, "text")
            : sql;
    }

    protected override string RenderBranch(SqlExpr branch, SqlExpr whole, bool numbered)
    {
        var sql = RenderExpr(branch, numbered);

        return
            StoredColumn.Of(whole) is { ColumnType: { } type } column
            && StoredColumn.Of(branch)?.ColumnType != type
            ? PostgreSqlColumnCasts.Cast(sql, branch, PostgreSqlColumnCasts.TypeOf(column))
            : sql;
    }

    private string Stored(SqlExpr value, ColumnCast cast)
    {
        var sql = RenderExpr(value);

        return StoredColumn.Of(value)?.ColumnType == cast.Type
            ? sql
            : PostgreSqlColumnCasts.Cast(sql, value, cast.Sql);
    }
}
