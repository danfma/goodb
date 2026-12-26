namespace Goodb.Abstractions.Querying;

/// <summary>
/// Reads a collection fetched together with its parent row, one column at a time. Every value reads as it does
/// through <see cref="IFieldReader"/>. How the elements travel is fixed per database: the SQL is compiled into the
/// application, so a provider must keep reading the format that the generator of its major version writes.
/// </summary>
public interface ICollectionReader
{
    /// <summary>
    /// Reads the next column, forward only: one value per element, in the same element order for every column
    /// of the collection. An empty collection gives empty columns.
    /// </summary>
    /// <typeparam name="T">The CLR type of the column; nullable when the column may hold NULL.</typeparam>
    /// <returns>The column's values.</returns>
    T[] ReadColumn<T>();

    /// <summary>
    /// Reads the collection of values (037) that one element of a column holds. Such an element travels as one text,
    /// read with <see cref="ReadColumn{T}"/> as a <see cref="string"/>: a database has no array of arrays of different
    /// lengths.
    /// </summary>
    /// <typeparam name="T">The CLR type of one value.</typeparam>
    /// <param name="element">The element, not NULL.</param>
    /// <returns>The values, in their order.</returns>
    T[] ReadArray<T>(string element);

    /// <summary>As <see cref="ReadArray{T}"/>, for a <c>Map</c>.</summary>
    /// <typeparam name="TKey">The CLR type of the keys.</typeparam>
    /// <typeparam name="TValue">The CLR type of the values.</typeparam>
    /// <param name="element">The element, not NULL.</param>
    /// <returns>The entries.</returns>
    System.Collections.Generic.Dictionary<TKey, TValue> ReadMap<TKey, TValue>(string element)
        where TKey : notnull;
}
