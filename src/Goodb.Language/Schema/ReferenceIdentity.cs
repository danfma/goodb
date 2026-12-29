using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Reference equality comparer compatible with <c>netstandard2.0</c>.</summary>
internal sealed class ReferenceIdentity<T> : IEqualityComparer<T>
    where T : class
{
    public static readonly ReferenceIdentity<T> Instance = new();

    private ReferenceIdentity() { }

    public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

    public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
}

/// <summary>Reference equality on the entity paired with ordinal equality on a member name.</summary>
internal sealed class ReferenceMemberIdentity<T> : IEqualityComparer<(T Owner, string Member)>
    where T : class
{
    public static readonly ReferenceMemberIdentity<T> Instance = new();

    private ReferenceMemberIdentity() { }

    public bool Equals((T Owner, string Member) x, (T Owner, string Member) y) =>
        ReferenceEquals(x.Owner, y.Owner)
        && string.Equals(x.Member, y.Member, StringComparison.Ordinal);

    public int GetHashCode((T Owner, string Member) obj) =>
        (RuntimeHelpers.GetHashCode(obj.Owner) * 397)
        ^ StringComparer.Ordinal.GetHashCode(obj.Member);
}
