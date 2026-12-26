using System.Collections.Generic;
using Goodb.Abstractions.Querying;

namespace Goodb.Core.Persistence.Logging;

/// <summary>
/// Notes what is bound and hands it on, as it came, to the writer of the provider. Without one, it only notes. Each
/// value is noted first, so that one the provider refuses is in the log of the failure.
/// </summary>
internal sealed class ParameterRecorder(IParameterWriter? provider, BoundParameters bound)
    : IParameterWriter
{
    public void Write<T>(int index, T value)
    {
        bound.Add(index, value, static x => ParameterText.Of(x));
        provider?.Write(index, value);
    }

    public void WriteList<T>(int index, IReadOnlyList<T> values)
    {
        bound.Add(index, values, static x => ParameterText.List(x));
        provider?.WriteList(index, values);
    }

    public void WriteArray<T>(int index, IReadOnlyCollection<T> values)
    {
        bound.Add(index, values, static x => ParameterText.List(x));
        provider?.WriteArray(index, values);
    }

    public void WriteMap<TKey, TValue>(int index, IReadOnlyDictionary<TKey, TValue> entries)
        where TKey : notnull
    {
        bound.Add(index, entries, static x => ParameterText.Map(x));
        provider?.WriteMap(index, entries);
    }

    public void WriteMapKey<TKey>(int index, TKey key)
        where TKey : notnull
    {
        bound.Add(index, key, static x => ParameterText.Of(x));
        provider?.WriteMapKey(index, key);
    }

    public void WriteMapValue<TValue>(int index, TValue value)
    {
        bound.Add(index, value, static x => ParameterText.Of(x));
        provider?.WriteMapValue(index, value);
    }
}
