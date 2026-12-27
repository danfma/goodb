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

        return Over(_ => session, dialect, options, []);
    }

    /// <summary>
    /// A session over a driver session of a connection of the application that was given session values (067). The values
    /// are refused as by <see cref="ISessionFactory.OpenSessionAsync(IReadOnlyList{ISessionValues}, CancellationToken)"/>,
    /// before <paramref name="open"/> is called.
    /// </summary>
    /// <param name="open">
    /// Makes the session of the provider from the settings of the values, none for an empty list. It writes none of them.
    /// With settings, it has to refuse a connection without a transaction, and, where
    /// <see cref="IDbSession.HoldsPolicies"/> is true, to compare them with those of the transaction before every statement
    /// that has <see cref="Abstractions.Querying.PreparedStatement.PolicedTables"/> or
    /// <see cref="Abstractions.Querying.PreparedStatement.ReadsSessionValues"/>, and refuse a missing or different one:
    /// the session takes the values as held, and lets those statements through.
    /// </param>
    /// <param name="dialect">The dialect of the provider, whose placeholders the log names.</param>
    /// <param name="options">The options of the application.</param>
    /// <param name="values">The records of session values that the application says it applied.</param>
    /// <returns>A session.</returns>
    public static ISession Over(
        Func<IReadOnlyList<SessionSetting>, IDbSession> open,
        ISqlDialect dialect,
        GoodbOptions options,
        IReadOnlyList<ISessionValues> values
    )
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);

        var held = HeldValues.OverCallersConnection(values);

        return new Session(Logged(open(held.Settings), dialect, options), held);
    }

    private static IDbSession Logged(
        IDbSession session,
        ISqlDialect dialect,
        GoodbOptions options
    ) => SqlLog.From(dialect, options) is { } log ? new LoggedSession(session, log) : session;
}
