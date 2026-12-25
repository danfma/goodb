namespace Goodb.Provider.PostgreSql;

/// <summary>
/// Which call of a session is running, and what it was left to do. The driver refuses to close a connection while a
/// call runs on it, and never gives it back to the pool then: that call closes it when it ends. Each step is one
/// atomic exchange, so a query pays no lock and no allocation for it.
/// </summary>
/// <remarks>
/// A struct, so that a session allocates nothing for it. It changes in place: its field is not to be read-only, and it
/// is not to be copied.
/// <para>
/// One mark, for a session runs one call at a time. It leans on the driver to refuse the second one: two calls made at
/// once, where the second starts on the driver after the first ended there and before its mark is gone, are not covered.
/// </para>
/// </remarks>
internal struct RunningCall
{
    private int _state;

    public bool IsCommit => (State)Volatile.Read(ref _state) == State.Committing;

    public bool IsDisposed => IsDisposedState((State)Volatile.Read(ref _state));

    /// <exception cref="ObjectDisposedException">The session was disposed.</exception>
    public void ThrowIfDisposed() => ThrowIfDisposed((State)Volatile.Read(ref _state));

    /// <summary>Marks a call as running.</summary>
    /// <returns>
    /// Whether the mark is this call's, to <see cref="Leave"/>. It is not while another call runs, and then the
    /// driver refuses this one.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The session was disposed.</exception>
    public bool Enter() => Enter(State.Running) == State.Idle;

    /// <summary>Marks a commit as running, of which there is one at a time.</summary>
    /// <exception cref="InvalidOperationException">Another commit runs.</exception>
    public bool EnterCommit()
    {
        var found = Enter(State.Committing);

        // Refused here: the end of a second commit would drop the transaction of the first.
        if (found == State.Committing)
        {
            throw new InvalidOperationException("The transaction is already being committed.");
        }

        return found == State.Idle;
    }

    /// <summary>Like <see cref="Enter()"/>, for what is done to a disposed session too.</summary>
    public bool TryEnter() => Exchange(State.Running, State.Idle) == State.Idle;

    /// <summary>Ends the running call, unless something was left to it.</summary>
    /// <returns>
    /// What the caller has to do. After <see cref="LeftToDo.RollBack"/> it still runs, and leaves again.
    /// </returns>
    public LeftToDo Leave()
    {
        while (true)
        {
            var state = (State)Volatile.Read(ref _state);

            var (next, left) = state switch
            {
                State.RollbackPending => (State.Running, LeftToDo.RollBack),
                State.ClosePending => (State.Closed, LeftToDo.Close),
                _ => (State.Idle, LeftToDo.Nothing),
            };

            if (Exchange(next, state) == state)
            {
                return left;
            }
        }
    }

    /// <summary>Takes over the rollback of the transaction, or leaves it to the call that runs.</summary>
    /// <returns>Whether the caller rolls back now, as the running call that it then has to leave.</returns>
    public bool TakeRollback()
    {
        while (true)
        {
            var found = Exchange(State.Running, State.Idle);

            if (found != State.Running)
            {
                return found == State.Idle;
            }

            if (Exchange(State.RollbackPending, State.Running) == State.Running)
            {
                return false;
            }
        }
    }

    /// <summary>Disposes of the session, which stays disposed.</summary>
    /// <returns>Whether the caller closes it now. It does not while a call runs, nor a second time.</returns>
    public bool Close()
    {
        while (true)
        {
            var state = (State)Volatile.Read(ref _state);

            if (IsDisposedState(state))
            {
                return false;
            }

            var next = state == State.Idle ? State.Closed : State.ClosePending;

            if (Exchange(next, state) == state)
            {
                return next == State.Closed;
            }
        }
    }

    private State Enter(State call)
    {
        var found = Exchange(call, State.Idle);

        ThrowIfDisposed(found);

        return found;
    }

    private static bool IsDisposedState(State state) => state is State.ClosePending or State.Closed;

    private static void ThrowIfDisposed(State state) =>
        ObjectDisposedException.ThrowIf(IsDisposedState(state), typeof(PostgreSqlSession));

    private State Exchange(State next, State expected) =>
        (State)Interlocked.CompareExchange(ref _state, (int)next, (int)expected);

    private enum State
    {
        Idle,
        Running,
        Committing,
        RollbackPending,
        ClosePending,
        Closed,
    }

    /// <summary>What the running call was left to do when it ends.</summary>
    internal enum LeftToDo
    {
        Nothing,
        RollBack,
        Close,
    }
}
