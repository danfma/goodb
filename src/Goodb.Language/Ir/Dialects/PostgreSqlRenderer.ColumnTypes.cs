using Goodb.SourceGeneration.Parsing.Functions;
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
        // A call is cast as the value of a statement is, and is no literal.
        : column.CallDefault is not null ? base.ColumnDefaultOf(column)
        : base.ColumnDefaultOf(column) is { } literal
            ? PostgreSqlColumnCasts.LiteralFor(column.ColumnType, column.DslType, literal)
        : null;

    // What a list of items holds is text for a text, which the column that has a type of its own takes by a cast.
    protected override string ItemValue(string value, StoredType type) =>
        ColumnCast.Of(type) is { } cast ? value + "::" + cast.Sql : base.ItemValue(value, type);

    protected override string OwnerValue(string placeholder, StoredType type) =>
        ColumnCast.Of(type) is { } cast ? placeholder + "::" + cast.Sql : placeholder;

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
        var placeholder = numbered ? Bound(index) : Marked(index);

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
            ParamValue { Cast: { } cast } x => Bound(x.Index) + "::" + cast.Sql,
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

    // Only a column of the very type is left as it is: PostgreSQL finds the type of a UNION ALL two blocks at a time, and
    // takes a NULL or a text it does not know yet for a text.
    protected override string RenderConverted(
        string sql,
        SqlExpr expression,
        GoodbType from,
        StoredType to
    ) =>
        expression is ColumnExpr column && column.Stored == to
            ? sql
            : PostgreSqlColumnCasts.Cast(
                sql,
                expression,
                ColumnCast.Of(to)?.Sql ?? TypeName(to.Value.Name)
            );

    // An argument of a parameter with a column type (062): a column of that very type is passed as it is, and anything
    // else is cast, a parameter and so a literal of a unit included, since the function may have no other of its types.
    private string OfColumnType(string sql, SqlExpr argument, FunctionParameter parameter) =>
        StoredColumn.Of(argument) is { } column
        && (column.ColumnType?.Sql ?? TypeName(column.ValueType.Name)) == parameter.ColumnType?.Sql
            ? sql
            : PostgreSqlColumnCasts.Cast(sql, argument, PostgreSqlColumnCasts.TypeOf(parameter));

    private string Stored(SqlExpr value, ColumnCast cast)
    {
        var sql = RenderExpr(value);

        return StoredColumn.Of(value)?.ColumnType == cast.Type
            ? sql
            : PostgreSqlColumnCasts.Cast(sql, value, cast.Sql);
    }
}
