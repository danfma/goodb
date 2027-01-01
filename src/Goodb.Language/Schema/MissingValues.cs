using System.Linq;
using Goodb.SourceGeneration.Ir;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Whether what an expression computes is missing wherever a value that it reads is (106), in every database. What is not
/// known to be is said not to be, so that the value is guarded.
/// </summary>
internal static class MissingValues
{
    /// <param name="expression">What is computed.</param>
    /// <param name="name">
    /// The name that the value has in it, as a column of no table; null for a row, every column of which is missing with it.
    /// </param>
    public static bool Follow(SqlExpr expression, string? name)
    {
        bool Follows(SqlExpr x) => Follow(x, name);

        return expression switch
        {
            ColumnExpr { Alias: null } column => name is null || column.Column == name,
            GroupExpr x => Follows(x.Inner),
            NegateExpr x => Follows(x.Operand),
            ComplementExpr x => Follows(x.Operand),
            NotExpr x => Follows(x.Operand),
            CastExpr x => Follows(x.Operand),
            TextCastExpr x => Follows(x.Operand),
            FitExpr x => Follows(x.Operand),
            ByteRangeExpr x => Follows(x.Operand),
            ComparedWholeExpr x => Follows(x.Operand),
            MomentPartExpr x => Follows(x.Moment),
            LikeExpr x => Follows(x.Text),
            // One of no values is false, without what it asks of.
            InExpr x => x.Items.Count > 0 && Follows(x.Operand),
            ArithmeticExpr x => Follows(x.Left) || Follows(x.Right),
            BitExpr x => Follows(x.Left) || Follows(x.Right),
            ConcatExpr x => Follows(x.Left) || Follows(x.Right),
            ComparisonExpr x => Follows(x.Left) || Follows(x.Right),
            InZoneExpr x => Follows(x.Instant) || Follows(x.Zone),
            InstantOfPlaceExpr x => Follows(x.Day) || Follows(x.Time) || Follows(x.Zone),
            TextFunctionExpr x => Follows(x.Text) || x.Argument is { } sought && Follows(sought),
            // 'false && missing' is false, and 'true || missing' is true.
            LogicalExpr x => Follows(x.Left) && Follows(x.Right),
            CoalesceExpr x => Follows(x.Value) && Follows(x.Fallback),
            CaseExpr x => Follows(x.Then) && Follows(x.Otherwise),
            GuardedExpr x => Follows(x.Value) || x.Guards.Any(Follows),
            _ => false,
        };
    }
}
