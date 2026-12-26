namespace Goodb.Abstractions.Querying;

/// <summary>
/// No-boxing column reader passed to generated materializers. Implementations route the generic
/// <see cref="GetValue{T}"/> to the provider's typed read path (spec FR-019).
/// </summary>
/// <remarks>
/// A provider reads a <see cref="System.DateTime"/> column, with or without a zone, keeping the ticks of a value
/// without one: the generated code removes the kind of a wall-clock time
/// (<see cref="Mapping.WallClockDateTime.FromStored(System.DateTime)"/>).
/// </remarks>
public interface IFieldReader
{
    /// <summary>Returns whether the column at <paramref name="ordinal"/> is database NULL.</summary>
    /// <param name="ordinal">Zero-based column ordinal.</param>
    /// <returns><see langword="true"/> if the column is NULL.</returns>
    bool IsNull(int ordinal);

    /// <summary>Reads the column at <paramref name="ordinal"/> as <typeparamref name="T"/> without boxing.</summary>
    /// <typeparam name="T">The CLR type to read.</typeparam>
    /// <param name="ordinal">Zero-based column ordinal.</param>
    /// <returns>The typed value.</returns>
    T GetValue<T>(int ordinal);

    /// <summary>
    /// Reads the collection of values (037) that the column at <paramref name="ordinal"/> holds, in its order: an array
    /// column on PostgreSQL, a JSON array on SQLite. A <see cref="System.DateTime"/> reads as
    /// <see cref="GetValue{T}"/> reads one.
    /// </summary>
    /// <typeparam name="T">The CLR type of one value.</typeparam>
    /// <param name="ordinal">Zero-based column ordinal.</param>
    /// <returns>The values.</returns>
    T[] GetArray<T>(int ordinal);

    /// <summary>
    /// Reads the <c>Map</c> of values (037) that the column at <paramref name="ordinal"/> holds. A
    /// <see cref="System.DateTime"/>, as key or value, reads as <see cref="GetValue{T}"/> reads one. The order of the
    /// entries is not told.
    /// </summary>
    /// <typeparam name="TKey">The CLR type of the keys.</typeparam>
    /// <typeparam name="TValue">The CLR type of the values.</typeparam>
    /// <param name="ordinal">Zero-based column ordinal.</param>
    /// <returns>The entries.</returns>
    System.Collections.Generic.Dictionary<TKey, TValue> GetMap<TKey, TValue>(int ordinal)
        where TKey : notnull;

    /// <summary>Opens the collection that starts at <paramref name="ordinal"/> and spans one ordinal per column.</summary>
    /// <param name="ordinal">Zero-based ordinal of the collection's first column.</param>
    /// <returns>A reader over the collection's columns.</returns>
    ICollectionReader GetCollection(int ordinal);
}
