namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Which changes of the type of a column may be written without <c>declare</c> (044): those that refuse no value that is
/// there and lose none, as for the change of a GoodbQL type (031).
/// </summary>
internal static class ColumnTypeChange
{
    /// <param name="dslType">The GoodbQL type of the member as it is to be.</param>
    /// <param name="from">The type that the column has; null for that of its GoodbQL type.</param>
    /// <param name="to">The type that it takes; null for that of its GoodbQL type.</param>
    public static bool Allows(string dslType, DatabaseColumnType? from, DatabaseColumnType? to)
    {
        if (from == to)
        {
            return true;
        }

        // Every column type that the table takes for a 'Uuid' holds each of them as it is.
        if (dslType == "Uuid")
        {
            return ColumnTypeTable.IsTaken(from, dslType) && ColumnTypeTable.IsTaken(to, dslType);
        }

        if (to is not { } target)
        {
            return from is not { } left || ColumnTypeTable.IsHeldByItsOwn(left, dslType);
        }

        if (target.IsUnboundedText)
        {
            return dslType == "String"
                || (
                    dslType == "Char"
                    && (from is not { } left || ColumnTypeTable.IsHeldByItsOwn(left, dslType))
                );
        }

        if (dslType == "Decimal")
        {
            return target.IsUnboundedNumber
                ? from is not { } number || ColumnTypeTable.IsHeldByItsOwn(number, dslType)
                : Widens(from, target);
        }

        return dslType is "String" or "Char"
            && target.Name == "varchar"
            && from is { Characters: { } fromLength }
            && target.Length is { } toLength
            && fromLength <= toLength;
    }

    /// <summary>
    /// Whether every number of the one has the digits of the other, before the point and after it (079). PostgreSQL
    /// does not read the table for such a change with the same digits after the point.
    /// </summary>
    private static bool Widens(DatabaseColumnType? from, DatabaseColumnType target) =>
        from?.Digits is { } source
        && target.Digits is { } held
        && held.Scale >= source.Scale
        && held.Precision - held.Scale >= source.Precision - source.Scale;

    /// <summary>The type as a message names it.</summary>
    public static string Named(string dslType, DatabaseColumnType? type) =>
        type?.Sql ?? $"the {dslType}";
}
