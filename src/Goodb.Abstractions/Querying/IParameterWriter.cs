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
    /// Binds a whole list as the one parameter <paramref name="index"/>, for <c>in</c> and <c>not in</c>: the
    /// statement does not depend on how many values it holds.
    /// </summary>
    /// <typeparam name="T">The CLR type of the values.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="values">The values; may be empty.</param>
    void WriteList<T>(int index, System.Collections.Generic.IReadOnlyList<T> values);

    /// <summary>
    /// Binds the values of a collection (037) as the one parameter <paramref name="index"/>, in the form its column
    /// has: an array on PostgreSQL, a JSON array on SQLite. A <c>Map</c> is bound as the JSON text that
    /// <see cref="Mapping.ValueCollectionJson.Map"/> writes.
    /// </summary>
    /// <typeparam name="T">The CLR type of the values.</typeparam>
    /// <param name="index">One-based positional parameter index.</param>
    /// <param name="values">The values, none of them null; may be empty.</param>
    void WriteArray<T>(int index, System.Collections.Generic.IReadOnlyCollection<T> values);
}
