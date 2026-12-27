namespace Goodb.Abstractions.Querying;

/// <summary>
/// No-boxing parameter binder used by generated, prebuilt statements. Implementations route the
/// generic <see cref="Write{T}"/> to the provider's typed parameter path (spec FR-019/FR-041).
/// </summary>
/// <remarks>
/// A provider takes a <see cref="System.DateTime"/> as an instant (<see cref="Mapping.UtcInstant"/>) and a
/// <see cref="Mapping.WallClockDateTime"/>, nullable or not, as a date and time without a zone.
/// </remarks>
public interface IParameterWriter
{
    /// <summary>Binds <paramref name="value"/> as the positional parameter <paramref name="index"/>.</summary>
    /// <typeparam name="T">The CLR type of the value.</typeparam>
    /// <param name="index">One-based positional parameter index (<c>$1</c>, <c>$2</c>, …).</param>
    /// <param name="value">The value to bind.</param>
    void Write<T>(int index, T value);

    /// <summary>
    /// Binds a whole list as the one parameter <paramref name="index"/>: the values of <c>in</c> and <c>not in</c>, or
    /// one column of the rows that a statement writes. The statement does not depend on how many values it holds, and
    /// gets every one, NULL and repeated ones included, in the order of the list.
    /// </summary>
    /// <typeparam name="T">The CLR type of the values.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="values">The values; may be empty.</param>
    void WriteList<T>(int index, System.Collections.Generic.IReadOnlyList<T> values);

    /// <summary>
    /// Binds the values of a collection (037) as the one parameter <paramref name="index"/>, in the form its column
    /// has: an array on PostgreSQL, a JSON array on SQLite.
    /// </summary>
    /// <typeparam name="T">The CLR type of the values.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="values">The values, none of them null; may be empty.</param>
    void WriteArray<T>(int index, System.Collections.Generic.IReadOnlyCollection<T> values);

    /// <summary>
    /// Binds the entries of a <c>Map</c> of values (037) as the one parameter <paramref name="index"/>: <c>jsonb</c> on
    /// PostgreSQL, a JSON object on SQLite.
    /// </summary>
    /// <typeparam name="TKey">The CLR type of the keys.</typeparam>
    /// <typeparam name="TValue">The CLR type of the values.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="entries">The entries, no value of them null; may be empty.</param>
    /// <exception cref="System.ArgumentException">Two keys are one at the precision they are stored with.</exception>
    void WriteMap<TKey, TValue>(
        int index,
        System.Collections.Generic.IReadOnlyDictionary<TKey, TValue> entries
    )
        where TKey : notnull;

    /// <summary>
    /// Binds the key of one entry of a <c>Map</c>, which a statement sets, removes or asks for, as the name that the
    /// stored entry has.
    /// </summary>
    /// <typeparam name="TKey">The CLR type of the key.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="key">The key.</param>
    void WriteMapKey<TKey>(int index, TKey key)
        where TKey : notnull;

    /// <summary>Binds the value of one entry of a <c>Map</c>, in the form it has inside the stored map.</summary>
    /// <typeparam name="TValue">The CLR type of the value.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="value">The value, not null.</param>
    void WriteMapValue<TValue>(int index, TValue value);
}
