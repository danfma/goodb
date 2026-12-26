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
    /// Reads the next column, which holds a collection of values (037) in each element, as
    /// <see cref="ReadColumn{T}"/> reads one of values. How the collections travel is between the provider and its SQL.
    /// </summary>
    /// <typeparam name="T">The CLR type of one value.</typeparam>
    /// <returns>The values of each element, in their order; null for an element whose column is NULL.</returns>
    T[]?[] ReadArrayColumn<T>();

    /// <summary>As <see cref="ReadArrayColumn{T}"/>, for a <c>Map</c>.</summary>
    /// <typeparam name="TKey">The CLR type of the keys.</typeparam>
    /// <typeparam name="TValue">The CLR type of the values.</typeparam>
    /// <returns>The entries of each element; null for an element whose column is NULL.</returns>
    System.Collections.Generic.Dictionary<TKey, TValue>?[] ReadMapColumn<TKey, TValue>()
        where TKey : notnull;
}
