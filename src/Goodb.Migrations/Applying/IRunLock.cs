using Goodb.Abstractions.Providers;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The lock of a database for as long as a run of migrations, held by the session that runs them, so that losing the
/// lock with the session is losing the run. Disposing it gives it up.
/// </summary>
internal interface IRunLock : IAsyncDisposable
{
    /// <summary>The session that holds the lock, which runs the migrations.</summary>
    IDbSession Session { get; }

    /// <summary>Whether the session still holds it: what ran on the session may have given it up.</summary>
    ValueTask<bool> IsHeldAsync(CancellationToken cancellationToken);

    /// <summary>Gives the session what a session that has run nothing has, but for the lock.</summary>
    ValueTask ResetAsync(CancellationToken cancellationToken);
}
