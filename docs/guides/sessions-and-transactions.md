# Sessions And Transactions

A session is a connection that runs your queries and mutations. It is stateless: it caches no entities and tracks no changes, so
every read, `GetAsync` included, goes to the database. Two reads of the same key are two statements and two instances; keep the
first one if you need it again. Opening a session does not begin a transaction.

## Connecting To PostgreSQL

`GoodbPostgres.CreateSessionFactory` takes a connection string, or a data source of Npgsql that you configured, for what a
string does not say, such as a certificate, a password that changes, or connections that are shared with other code:

```csharp
await using var dataSource = new NpgsqlDataSourceBuilder(connectionString).Build();
await using var factory = GoodbPostgres.CreateSessionFactory(dataSource);
```

- The data source stays yours: disposing the factory does not dispose it.
- `GoodbPostgres.EnsureCreatedAsync` takes the result of `GoodbPostgres.CreateDataSource(dataSource)`.
- `NpgsqlSlimDataSourceBuilder` leaves features out. Call `EnableArrays()` on it, which collections need, and
  `EnableTransportSecurity()` to encrypt.
- With a connection string, `SSL Mode` means what it means to Npgsql: without one, the connection is encrypted when the server
  offers it, and is not when it does not. Use `SSL Mode=VerifyFull` where it has to be.

## One Unit, One Commit

Outside a transaction, each unit commits on its own as soon as it completes:

```csharp
await using var session = await factory.OpenSessionAsync();
await session.CreateUser(id, "ada@example.com", DateTime.UtcNow, 1); // already durable
```

A mutation with a `with` block runs several statements, and is still all-or-nothing: if one of them fails, none is kept.

## Several Units, One Transaction

Begin a transaction to group units. Every call on the session runs inside it, so nothing has to be passed around:

```csharp
await using var session = await factory.OpenSessionAsync();
await using var transaction = await session.BeginTransactionAsync();

await session.CreateList(listId, "Groceries");
await session.CreateTodo(todoId, "Milk", 0, false, listId);

await transaction.CommitAsync();
```

- Without `CommitAsync`, disposing the transaction or the session rolls everything back.
- If a call fails inside the transaction, `CommitAsync` throws. Dispose the transaction and run the whole unit of work again.
- A few calls throw without a statement having failed, and leave the transaction as it was, able to commit: a negative `skip`
  or `take`; a date and time of the wrong kind passed to a mutation with a `with` block, which is checked before its first
  statement; and an `insert` that a trigger of the database turns into nothing.
- A `returning` that finds no row is not a failure: it gives `null` ([Returning](queries-and-mutations.md#returning)).
- After the transaction ends, the session goes back to one commit per unit, and can begin another transaction.
- The units of a [group](queries-and-mutations.md#groups) take part like any other: `session.Todos.Create(…)` and
  `transaction.Session.Todos.Create(…)` both run inside the transaction.

## Two Transactions At Once

A session has one connection and so at most one active transaction. Open one session per transaction. Each transaction carries
its session, so the code shows where every call runs:

```csharp
await using var orders = await ordersSession.BeginTransactionAsync();
await using var audit = await auditSession.BeginTransactionAsync();

await audit.Session.RecordAttempt(attemptId);
await audit.CommitAsync(); // kept even if the order fails

await orders.Session.CreateOrder(orderId);
await orders.CommitAsync();
```

## Code That Must Be Atomic Wherever It Runs

`JoinOrBeginTransactionAsync` joins the caller's transaction, or begins one when there is none:

```csharp
static async Task Transfer(ISession session, Guid from, Guid to, int amount)
{
    await using var transaction = await session.JoinOrBeginTransactionAsync();

    await session.Withdraw(from, amount);
    await session.Deposit(to, amount);

    await transaction.CommitAsync();
}
```

When it joined, the commit only reports that this part is done and the outer transaction decides. Leaving without the commit makes
the outer transaction impossible to commit.

## One Call At A Time

A session has one connection and runs one call at a time. Finish a call, an `await foreach` included, before the next one;
open another session for work that runs at the same time.

- **PostgreSQL** refuses a second call with `NpgsqlOperationInProgressException`: two calls at once, and also a call, a
  `CommitAsync` or a `BeginTransactionAsync` while a query is still being enumerated (the last one throws
  `InvalidOperationException`). A rollback called while a `CommitAsync` waits is refused too, and so is a second
  `CommitAsync` (with `InvalidOperationException`): the first commit goes on, and the transaction stays active until it
  ends. A commit or a rollback that is refused because a query or another statement is running or being enumerated is
  another matter: it discards the transaction, which is rolled back (by the running call, when it ends, if one is
  running), and a query cannot be read further.
- **SQLite** lets a session write, and commit, while it enumerates its own query. Code that relies on it fails on
  PostgreSQL. While a call that writes outside a transaction, `BeginTransactionAsync` or `CommitAsync` has not ended,
  another call on the same session throws `InvalidOperationException`; only a rollback or disposing the session is taken.
  Both give up a `CommitAsync` that is waiting; a begin or a write outside a transaction that is waiting is given up only
  by its token or by disposing the session. Await the call that was given up before using the session again. When a
  rollback and a waiting commit meet, the commit may already have won, and the rollback then has nothing to undo and ends
  without an error: the result of the `CommitAsync` says which of the two happened.
- Disposing a SQLite session waits for what is using the connection: an attempt of a wait, the first step of a statement
  (all the rows, for a write outside a transaction), so the thread that disposes may block that long. It does not wait for
  the further rows of a query that is still being enumerated: end the enumeration first. Parameter binders and row
  materializers can run while the session holds the connection: they must not wait for another thread that disposes,
  commits or rolls back that same session.

## Disposing While A Call Runs

A caller that stops waiting for a call (`Task.WaitAsync` with a time limit, `Task.WhenAny`) and leaves its `await using`
disposes a session that is still busy. The session is disposed at once and takes no further statement, but the call itself
may go on. After that, a `CommitAsync` of the session's provider (`IDbSession`) throws `ObjectDisposedException`: that call
committed nothing. The transaction was rolled back, unless an earlier `CommitAsync` had ended or still runs, whose own
result says what was kept. A `RollbackAsync` has nothing to do; PostgreSQL refuses it, with the same exception, while the
abandoned call still runs. The transaction of an `ISession` refuses both as already completed.

- **PostgreSQL**: disposing neither throws nor waits, and cancels nothing. The running call keeps the connection and
  gives it back to the pool when it ends. So a pool can be short of one connection for as long as that call takes: up to
  the command timeout for a statement, and until the lock is free for a commit or for the schema lock that a migration
  waits for. To end a call sooner, pass it a cancellation token and cancel that.
  - What the call does is kept or not as if the session were still there. A commit goes on, and its result is the answer
    of the database, also when closing the connection fails after it. A write outside a transaction commits on its own.
    Work inside a transaction that was not committing is rolled back when the call ends.
  - The abandoned call still returns or throws for whoever awaits it. A query gives the row it was waiting for, and throws
    `ObjectDisposedException` when it is asked for the next one.
  - Disposed between two rows of a query, when no call is running, the session closes there and then. The driver first
    reads the rest of the answer, so this disposal can wait for the server.
- **SQLite**: disposing gives up a write or a `BeginTransactionAsync` that waits for a lock, which then throws
  `ObjectDisposedException`, and a commit that waits, which fails. It waits for a statement that is running, as described
  above. No lock is left behind.

## After An Error

- Inside a transaction, after a call failed or was cancelled, roll back: the commit is refused. After a statement failed,
  PostgreSQL also refuses every following call of that transaction, reads included (error `25P02`); SQLite runs them, and
  what they wrote goes away with the rollback. When the error is one that makes SQLite undo the whole transaction, the next
  call throws `InvalidOperationException` instead.
- Outside a transaction the session stays usable.
- A PostgreSQL session whose connection broke stays broken: dispose it and open another. A commit that was sent and failed
  because the connection broke does not tell whether it happened.
- When the driver already knows that the connection broke, a commit is not sent, and nothing was committed. `CommitAsync` throws
  `LostTransactionException`, a `DbException` with `IsTransient`. On the transaction of an `ISession` it throws
  `InvalidOperationException` instead when a call had failed before, as after any failed call. When the commit is the first to meet the break, it is sent, and what became of
  it is not known: any other `DbException`.

## Locks And Waiting On SQLite

A SQLite database has one writer at a time, and in the default journal mode a writer can commit only when no one is reading.
Goodb waits for both, for as long as `Default Timeout` in the connection string says (30 seconds unless given; `0` is no
limit), and then throws `SqliteException` with error code 5. What follows is about a database in a file. A shared in-memory
database locks table by table, and a write that finds its table being read is left to the driver, which does not look at
the token.

- A write outside a transaction runs between its own `BEGIN IMMEDIATE` and `COMMIT`. A mutation that returns a row, an
  `insert` included, gives it only after the commit, so a row you received is stored. When the call throws, nothing was
  written. Goodb tells a write by its first word (`INSERT`, `UPDATE`, `DELETE`, `REPLACE`), as in every statement it
  generates; SQL of your own that begins with `WITH` or a comment is left to the driver.
- `BeginTransactionAsync` issues `BEGIN IMMEDIATE`, so it takes the write lock at once. A second transaction waits there, even
  if it only means to read, and then reads what the first one committed. On PostgreSQL both begin without waiting.
- A cancelled token ends the wait of a write, of `BeginTransactionAsync` and of `CommitAsync`. A commit that is cancelled
  or times out rolls the transaction back.
- A read that has to wait, because a writer is committing, does not look at the token until the lock is free or the timeout
  ends.

Some waits cannot end, because the one holding the lock is waiting for you. Each of these throws after the timeout:

- Writing through one session, or committing a transaction of it, while another session's `await foreach` in the same code is
  still open. Read the rows first (collect them in a list), then write.
- Beginning a second transaction before the first one, in the same code, ended.

A transaction that another tool begins on the same file is usually **deferred**: it locks on its first statement, not at the
start. Two such transactions that both read and then write block each other, and one of them gets error 5 however long it is
ready to wait. It has to roll back and run again. Goodb's transactions are immediate and do not do this to one another.

## Migrating From `session.CommitAsync()`

Sessions used to begin a transaction when they opened, and `ISession` had `CommitAsync` and `RollbackAsync`. Both were removed, so
every old call site fails to compile. Choose for each one:

| Before | After |
| --- | --- |
| One unit, then `session.CommitAsync()` | Delete the commit. |
| Several units, then `session.CommitAsync()` | `await using var transaction = await session.BeginTransactionAsync();` before them and `transaction.CommitAsync()` after. |
| `session.RollbackAsync()` | Begin a transaction and dispose it without committing, or call `transaction.RollbackAsync()`. |
| Writes with no commit, to discard them | **No compile error, and they are now kept.** Begin a transaction and do not commit it. |
| `GetAsync` repeated for the same key, relying on the cached instance | **No compile error, and each call now reads the database.** Keep the first instance. |
| Several reads that need one snapshot | Under PostgreSQL's default isolation each statement already had its own snapshot, so nothing changes. On SQLite the transaction did give one view: begin one explicitly. |
