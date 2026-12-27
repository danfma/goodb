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
    /// <param name="transactionOwner">
    /// <see cref="TransactionOwner.Caller"/> when the driver session runs in a transaction of the application, so that
    /// its <see cref="IDbSession.BeginAsync"/> sets a savepoint.
    /// </param>
    /// <returns>A session.</returns>
    public static ISession Over(
        IDbSession session,
        ISqlDialect dialect,
        GoodbOptions options,
        TransactionOwner transactionOwner
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);

        return new Session(
            Logged(session, dialect, options, transactionOwner),
            HeldValues.NoneOverCallersConnection,
            transactionOwner
        );
    }

    private static IDbSession Logged(
        IDbSession session,
        ISqlDialect dialect,
        GoodbOptions options,
        TransactionOwner transactionOwner
    ) =>
        SqlLog.From(dialect, options) is { } log
            ? new LoggedSession(session, log, transactionOwner)
            : session;
}
