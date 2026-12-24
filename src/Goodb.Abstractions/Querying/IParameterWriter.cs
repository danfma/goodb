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
}
