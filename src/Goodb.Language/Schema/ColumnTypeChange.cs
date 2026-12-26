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
        // Every type that holds a 'Uuid' holds each of them as it is.
        if (from == to || dslType == "Uuid")
        {
            return true;
        }

        if (to is not { } target || target.IsUnboundedText)
        {
            return true;
        }

        return target.Name == "varchar"
            && from is { } source
            && source.IsCharacters
            && source.Length <= target.Length;
    }

    /// <summary>The type as a message names it.</summary>
    public static string Named(string dslType, DatabaseColumnType? type) =>
        type?.Sql ?? $"the {dslType}";
}
