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
}
