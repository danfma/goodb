using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Persistence.Logging;

namespace Goodb.Core.Persistence;

/// <summary>
/// What a provider does to the session of a connection that no factory opened, so that the options of the application
/// apply to it. For who writes a provider; an application asks its provider for the session.
/// </summary>
public static class ConfiguredSession
{
    /// <summary>A session over a driver session.</summary>
    /// <param name="session">The session of the provider, which is disposed with the one returned.</param>
    /// <param name="dialect">The dialect of the provider, whose placeholders the log names.</param>
    /// <param name="options">The options of the application.</param>
    /// <returns>A session.</returns>
    public static ISession Over(IDbSession session, ISqlDialect dialect, GoodbOptions options)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);

        return new Session(Logged(session, dialect, options), HeldValues.NoneOverCallersConnection);
    }

    private static IDbSession Logged(
        IDbSession session,
        ISqlDialect dialect,
        GoodbOptions options
    ) => SqlLog.From(dialect, options) is { } log ? new LoggedSession(session, log) : session;
}
