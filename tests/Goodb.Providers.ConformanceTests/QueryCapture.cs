using System.Reflection;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// A session that runs nothing and keeps the query that a generated method gives it, so that a test may read the rows of
/// that very statement in a way that the method does not.
/// </summary>
public class QueryCapture : DispatchProxy
{
    private ISession _session = null!;
    private object? _query;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod!.Name != nameof(ISession.QueryListAsync))
        {
            return targetMethod.Invoke(_session, args);
        }

        _query = args![0];

        throw new NotSupportedException("The query is kept, and not run.");
    }

    /// <summary>The query that <paramref name="call"/> sends to a session of the database of <paramref name="session"/>.</summary>
    public static CompiledQuery<TRow> Of<TRow>(
        ISession session,
        Func<ISession, ValueTask<IReadOnlyList<TRow>>> call
    )
    {
        var proxy = Create<ISession, QueryCapture>();
        var capture = (QueryCapture)(object)proxy;
        capture._session = session;

        // The method is stopped where it sends its statement.
        var stopped = call(proxy).AsTask().Exception;

        return capture._query as CompiledQuery<TRow>
            ?? throw new InvalidOperationException("The method sent no such query.", stopped);
    }
}
