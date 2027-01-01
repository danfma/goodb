using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What an index is over where a member of it is an expression (106): that of a computed member, which a migration writes
/// out.
/// </summary>
/// <param name="Expression">Its SQL, or null when the rules refuse it.</param>
/// <param name="Problem">Why they do; null when they do not, or when what is wrong is said of something else.</param>
internal sealed record IndexedExpression(IndexExpression? Expression, string? Problem)
{
    public const string ReadsNoMember =
        "it reads no member with a column, and so gives every row the same value";

    /// <summary>The type of what it computes.</summary>
    public GoodbType? Type { get; private init; }

    /// <summary>Whether it gives no value for some row.</summary>
    public bool CanBeNull { get; private init; }

    /// <param name="entity">The entity of the index.</param>
    /// <param name="expression">The expression, over the members of the entity.</param>
    /// <param name="members">What an index of the entity may name.</param>
    /// <param name="functions">The functions that the module of the entity may call.</param>
    /// <param name="convention">How the project names its columns.</param>
    /// <param name="holder">What is to hold the value, which a refusal names; an index where it is left out.</param>
    public static IndexedExpression Of(
        EntityModel entity,
        Expression expression,
        IReadOnlyList<PropertyModel> members,
        DeclaredFunctions functions,
        NamingConvention convention,
        RowValueHolder? holder = null
    )
    {
        var problems = new List<DiagnosticInfo>();

        var scope = new IndexExpressionScope(entity.Name, members, functions, convention, problems);

        if (new PredicateTranslator(scope).Read(expression) is not { } value)
        {
            return new IndexedExpression(null, problems.FirstOrDefault()?.Message);
        }

        if (RefusalOf(value.Sql, holder ?? RowValueHolder.Index) is { } refusal)
        {
            return new IndexedExpression(null, refusal);
        }

        return new IndexedExpression(
            new IndexExpression(
                value.Sql,
                ExpressionText.Of(expression),
                new EquatableArray<string>([
                    .. ColumnsOf(value.Sql).Select(x => x.Column).Distinct(),
                ])
            )
            {
                IsComputed = true,
            },
            null
        )
        {
            Type = value.Type,
            CanBeNull = value.CanBeNull,
        };
    }

    /// <summary>Why no index is over what is computed, and no column keeps it, or null.</summary>
    public static string? RefusalOf(SqlExpr sql, RowValueHolder holder)
    {
        if (ContainsAny<NowExpr>(sql))
        {
            return $"it reads 'now()', which is another instant each time, and {holder.Name} keeps what it was made with";
        }

        if (ContainsAny<InZoneExpr>(sql) || ContainsAny<InstantOfPlaceExpr>(sql))
        {
            return $"it asks for the clocks of a time zone, whose rules change; {ReasonsOfNoCall.StoreTheInstant}";
        }

        if (ContainsAny<TextCastExpr>(sql))
        {
            return "it makes a text of a value, or a value of a text, with 'as', which may depend on the settings of a connection; store it in a member";
        }

        if (SqlInspect.Any(sql, ReadsWithin))
        {
            return $"it reads inside a document or a collection, which {holder.Name} does not take; store the value in a member";
        }

        if (SqlInspect.Any(sql, x => !IsTaken(x)))
        {
            return $"a part of what it computes is not taken in {holder.Name}; store the value in a member";
        }

        return ColumnsOf(sql).Count > 0 ? null : ReadsNoMember;
    }

    /// <summary>
    /// Whether two are one to a database: neither asks for the parentheses, nor for what a column is in a key.
    /// </summary>
    public static bool IsSame(SqlExpr first, SqlExpr second) =>
        Compared(first).Equals(Compared(second));

    private static SqlExpr Compared(SqlExpr sql) =>
        new SqlRewriter(x => x) { DropsGroups = true }.Rewrite(sql);

    private static bool ReadsWithin(SqlExpr part) =>
        part
            is JsonValueExpr
                or MapItemExpr
                or CollectionQuestionExpr
                or CollectionChangeExpr
                or CollectionTextExpr;

    private static bool IsTaken(SqlExpr part) =>
        part
            is ColumnExpr
                or GroupExpr
                or GuardedExpr
                or WrittenValueExpr
                or NullExpr
                or LogicalExpr
                or ComparisonExpr
                or ComparedWholeExpr
                or ArithmeticExpr
                or ConcatExpr
                or CoalesceExpr
                or CastExpr
                or NotExpr
                or NegateExpr
                or IsNullExpr
                or LikeExpr
                or CaseExpr
                or InExpr
                or TextFunctionExpr
                or MomentPartExpr
                or DatabaseCallExpr;

    private static bool ContainsAny<T>(SqlExpr sql)
        where T : SqlExpr => SqlInspect.Any(sql, static x => x is T);

    /// <summary>Each column that is read, as often as it is.</summary>
    public static IReadOnlyList<ColumnExpr> ColumnsOf(SqlExpr sql)
    {
        var columns = new List<ColumnExpr>();

        SqlInspect.Any(
            sql,
            x =>
            {
                if (x is ColumnExpr column)
                {
                    columns.Add(column);
                }

                return false;
            }
        );

        return columns;
    }
}
