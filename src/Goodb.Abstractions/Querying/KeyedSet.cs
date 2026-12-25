using System.Collections;

namespace Goodb.Abstractions.Querying;

/// <summary>
/// The result of a <c>Set</c> (034): a read-only set over the elements that were read, in the order they were read, that
/// compares them by their key and by nothing else. A database without the uniqueness that the schema declares may give two
/// elements of one key: both are enumerated and counted, and the set operations see one key.
/// </summary>
/// <remarks>Safe to read from several threads at once.</remarks>
/// <typeparam name="T">The type of the elements.</typeparam>
public sealed class KeyedSet<T> : IReadOnlySet<T>
{
    // Up to here a search by comparing is as fast as one by hash, and needs nothing to be built.
    private const int SearchedWithoutIndex = 8;

    private readonly T[] _elements;
    private readonly IEqualityComparer<T> _comparer;
    private HashSet<T>? _index;

    /// <summary>Wraps <paramref name="elements"/>, which must not be changed afterwards.</summary>
    /// <param name="elements">The elements, in the order to enumerate them.</param>
    /// <param name="comparer">Compares two elements by their key.</param>
    public KeyedSet(T[] elements, IEqualityComparer<T> comparer)
    {
        ArgumentNullException.ThrowIfNull(elements);
        ArgumentNullException.ThrowIfNull(comparer);

        _elements = elements;
        _comparer = comparer;
    }

    /// <inheritdoc />
    public int Count => _elements.Length;

    // Built by whoever searches first; a reader that loses the race takes the index that won.
    private HashSet<T> Index =>
        Volatile.Read(ref _index)
        ?? Interlocked.CompareExchange(ref _index, new HashSet<T>(_elements, _comparer), null)
        ?? _index;

    /// <inheritdoc />
    public bool Contains(T item)
    {
        if (_elements.Length > SearchedWithoutIndex)
        {
            return Index.Contains(item);
        }

        foreach (var element in _elements)
        {
            if (_comparer.Equals(element, item))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public bool IsProperSubsetOf(IEnumerable<T> other) => Index.IsProperSubsetOf(other);

    /// <inheritdoc />
    public bool IsProperSupersetOf(IEnumerable<T> other) => Index.IsProperSupersetOf(other);

    /// <inheritdoc />
    public bool IsSubsetOf(IEnumerable<T> other) => Index.IsSubsetOf(other);

    /// <inheritdoc />
    public bool IsSupersetOf(IEnumerable<T> other) => Index.IsSupersetOf(other);

    /// <inheritdoc />
    public bool Overlaps(IEnumerable<T> other) => Index.Overlaps(other);

    /// <inheritdoc />
    public bool SetEquals(IEnumerable<T> other) => Index.SetEquals(other);

    // The array's own, so that enumerating costs what it did when a result was the array.
    /// <inheritdoc />
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_elements).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _elements.GetEnumerator();
}
