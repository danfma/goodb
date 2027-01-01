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
  `EnableTransportSecurity()` to encrypt. Without arrays, opening a session throws `InvalidOperationException` with the
  line to add. The first session of the data source asks the driver, which sends nothing to the server.
- With a connection string, `SSL Mode` means what it means to Npgsql: without one, the connection is encrypted when the server
  offers it, and is not when it does not. Use `SSL Mode=VerifyFull` where it has to be.

### The Version Of Npgsql

The provider is built against Npgsql 9.0.3, the lowest version its package takes, and an application may run it on a later
one, as a project on EF Core 10 does. Every change is tested on **11.0.0**. What depends on the driver is also tested on
**9.0.3** and **10.0.4** every night and before each release; no other version is tested.

- What Npgsql 10 changes for your own queries over your own connection is in its release notes: `date` and `time` read
  without a type give `DateOnly` and `TimeOnly`, and `PostgresException.BatchCommand` is `null` unless the connection string
  says `Include Failed Batched Command=true`. Neither needs a setting for Goodb.
- Npgsql 11 gives the error of a value that it cannot write, such as a text with half of a surrogate pair, as the
  `InnerException` of an `InvalidCastException`. Earlier versions throw it directly.
- To run the tests of the repository on another version: `-p:TestNpgsqlVersion=10.0.4`, with `-p:TestFramework=net10.0` for
  .NET 10. The provider stays built against the lowest one, as in the package.

### Prepared Statements

A `SqlStatement` is a text and its parameters. It prepares nothing, and no code of Goodb calls `Prepare`. Whether
PostgreSQL prepares a statement is up to Npgsql, in the connection string:

```text
Host=db;Database=shop;Username=app;Max Auto Prepare=50;Auto Prepare Min Usages=5
```

- `Max Auto Prepare` is how many statements a connection keeps prepared. It is `0`, which is off, unless you say it.
- `Auto Prepare Min Usages` is how often a text is sent on a connection before it is prepared (5 unless you say it).
- The text decides. A unit has one text, except one with clauses under `when`: it has one for each combination of the values
  that are given, and each counts.
- Behind a pooler in transaction mode, such as PgBouncer, a connection of Npgsql meets several connections of the
  server, and a prepared statement belongs to one of them. PgBouncer follows them from version 1.21 on, where its
  `max_prepared_statements` is not `0`. With an earlier version, or with `0`, leave `Max Auto Prepare` off.

## Logging the SQL

Give the factory an `ILoggerFactory` and every statement that Goodb sends is logged, the same way on PostgreSQL and SQLite:

```csharp
await using var factory = GoodbPostgres.CreateSessionFactory(
    connectionString,
    new PostgreSqlOptions { LoggerFactory = loggerFactory, LogParameterValues = false }
);
```

SQLite takes `SqliteOptions`, with the same two and what only SQLite has. Every `CreateSessionFactory` and `CreateDataSource`
takes the options of its provider. Without a `LoggerFactory`, nothing is added to the sessions.

With a logger, a read by key on SQLite allocated about 0.35 KB more than without one while `Debug` is off (13 KB without),
and 0.03 KB more with the category turned off; the difference in time was within the noise of the benchmark
(`LoggedReadByKeyBenchmarks`).

### ASP.NET Core

```csharp
using Goodb.Abstractions.Sessions;
using Goodb.Provider.PostgreSql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<ISessionFactory>(services =>
    GoodbPostgres.CreateSessionFactory(
        builder.Configuration.GetConnectionString("App")!,
        new PostgreSqlOptions { LoggerFactory = services.GetRequiredService<ILoggerFactory>() }
    )
);
```

The category is `Goodb.Sql`, filtered in `appsettings.json` as any other:

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Goodb.Sql": "Debug"
    }
  }
}
```

`"Debug"` shows every statement, `"Warning"` (or `"Information"`) only the failures, `"None"` nothing.

### A console application

With the `Microsoft.Extensions.Logging.Console` package:

```csharp
using Goodb.Provider.Sqlite;
using Microsoft.Extensions.Logging;

using var loggerFactory = LoggerFactory.Create(logging =>
    logging.AddSimpleConsole().AddFilter("Goodb.Sql", LogLevel.Debug)
);

await using var factory = GoodbSqlite.CreateSessionFactory(
    "Data Source=app.db",
    new SqliteOptions { LoggerFactory = loggerFactory }
);
```

### What is logged

The numbers and names are constants of `SqlLogEvents`, in `Goodb.Core.Persistence.Logging`, and do not change.

| Id | Name | Level | Properties |
| --- | --- | --- | --- |
| 1001 | `StatementExecuted` | Debug | `Sql`, `ElapsedMilliseconds`, `Rows`, `Parameters` |
| 1002 | `StatementStopped` | Debug | the same |
| 1003 | `StatementFailed` | Error | the same, and the exception |
| 1004 | `StatementCancelled` | Debug | the same |
| 1011 | `TransactionBegun` | Debug | `ElapsedMilliseconds` |
| 1012 | `TransactionCommitted` | Debug | `ElapsedMilliseconds` |
| 1013 | `TransactionRolledBack` | Debug | `ElapsedMilliseconds` |
| 1014 | `SchemaLocked` | Debug | `ElapsedMilliseconds` |
| 1015 | `TransactionFailed` | Error | `Operation`, `ElapsedMilliseconds`, and the exception |
| 1016 | `TransactionCancelled` | Debug | `Operation`, `ElapsedMilliseconds` |
| 1017 | `SavepointSet` | Debug | `ElapsedMilliseconds` |
| 1018 | `SavepointReleased` | Debug | `ElapsedMilliseconds` |
| 1019 | `SavepointRolledBack` | Debug | `ElapsedMilliseconds` |
| 1021 | `ConnectionFailed` | Error | `ElapsedMilliseconds`, and the exception |
| 1022 | `ConnectionCancelled` | Debug | `ElapsedMilliseconds` |

- Each statement has one entry. `Rows` is the rows affected by a write, or the rows read; for a failure or a cancellation, the
  rows read until then. A statement for which the driver counts no rows, as the creation of a table on PostgreSQL, says
  `-1`.
- A read is a stream: its time runs from the call to the end of the enumeration or its disposal, the time your code spends on
  each row included. A query that is never enumerated sends nothing and logs nothing; an enumerator that is never disposed
  logs nothing either.
- The statements of a mutation that travel together have one entry each, with the time of the whole batch. Outside a
  transaction and an [`atomic`](#all-or-nothing-atomic) block there is no `TransactionBegun` or `TransactionCommitted` for
  them. A block logs what it sends: the events of a transaction, or of a savepoint.
- `StatementStopped` says that the enumeration was disposed before its end. `GetAsync`, `QuerySingleOrDefault`, a `select one`
  and a mutation that returns one row take that row and stop, so this is their usual entry.
- A statement that the caller cancelled with its token is not an error. A `TransactionCancelled` of a rollback on SQLite
  comes after the transaction was rolled back: only the call was cancelled.
- A connection that opens has no entry; one that does not, as with a wrong password, is `ConnectionFailed`, and
  so is one whose `ConfigureConnection` throws.
- An exception thrown by your logger is not caught, as is usual with `ILogger`: it reaches the caller, also after a commit
  that did keep its work.
- On PostgreSQL, `BEGIN` travels with the next statement, so `TransactionBegun` takes no time of its own.
- With `Debug` off, the parameters of a statement that fails are read again for its entry, after it failed: a converter of
  yours runs once more, and a collection changed meanwhile is written as it is then.
- What a provider sends below Goodb's port is not logged: the `PRAGMA`s of SQLite, the `BEGIN` and `COMMIT` that it makes
  around a write outside a transaction, the rollback of a session disposed with its transaction open, or the queries of
  Npgsql about types. Nor are the [values of a session](multi-tenancy.md) and the check of its role. Npgsql has a log of its
  own for what reaches the driver.
- `goodb migration` commands are not logged.

`EnsureCreatedAsync` is logged when it is given a data source that was created with the options; with a connection string it is
not:

```csharp
await using var dataSource = GoodbPostgres.CreateDataSource(connectionString, options);
await GoodbPostgres.EnsureCreatedAsync(dataSource);
```

### Values of parameters

They are your users' data, so by default an entry names only the positions: `$1=?, $2=?` on PostgreSQL, `@p1=?, @p2=?` on
SQLite. `LogParameterValues = true` writes the values:

| Value | Written as |
| --- | --- |
| null | `null` |
| text, and `Json` or `JsonText`, which are text | `'…'`, with line breaks as escapes, such as `\r` and `\n` |
| `byte[]` | hexadecimal, `0x0A1B` |
| numbers, `bool`, `Guid` | in the invariant culture |
| dates and times | ISO 8601 |
| lists and arrays, as of `in` or a collection of values | `[1, 2, 3]` |
| maps | `{'key': 1}` |

Text stops at 200 characters and says its length (`'aaa…' (5000 characters)`), binary at 100 bytes (`0x…… (300 bytes)`), and
a list or a map stops listing items once it has passed 200 characters (`… (1000 items)`).

**The exception of the driver is logged as it is, and may hold values, whatever `LogParameterValues` says.**

- Npgsql leaves the detail of an error out (`Key (email)=(…) already exists` reads `Detail redacted…`) unless the connection
  string has `Include Error Detail=true`. Do not turn it on where the log must not hold data.
- The message of PostgreSQL itself is not redacted. Some quote the value they could not take, as
  `invalid input syntax for type integer: "…"`, and a function of yours that raises an error says what you wrote in it.
- An exception thrown while a row is read into your types may quote the stored value.

Filter the `Error` entries, or what your logger writes of exceptions, if that matters.

## One Unit, One Commit

Outside a transaction, each unit commits on its own as soon as it completes:

```csharp
await using var session = await factory.OpenSessionAsync();
await session.CreateUser(id, "ada@example.com", DateTime.UtcNow); // already durable
```

Goodb opens no transaction that nobody asked for. A mutation of [several commands](mutations.md#several-commands-and-atomic)
sends no `BEGIN` and sets no savepoint outside of an `atomic` block, on either database, also when a `with` takes more than
one round trip: **what a command wrote before another failed may stay** when there is no transaction. A transaction of yours
undoes it, as it does for any two calls.

One command is always all or nothing, also when Goodb makes several statements of it, as of one that changes a
[collection with a table of its own](references-and-collections.md#collections-with-a-table-of-their-own): it joins your transaction or
its block, or sends a `BEGIN` and a `COMMIT` of its own, one round trip more.

A `StatementBatch` that you build yourself and run with `ExecuteBatchAsync` is sent once: after a failure, outside a
transaction its statements may have written, so build a new one. Once a call took it, it takes no other statement.

The statements that need no value from the database between them are sent together, so a parent and its children, with keys
that you give, take one round trip on PostgreSQL. You write nothing for it, and neither that nor what PostgreSQL undoes by
itself when such a batch fails is a promise of the language.

When a mutation writes in more than one command, not all in one `atomic` block, and those commands cannot travel in one round
trip on PostgreSQL (for example because a later command needs a `@generated` or `@default(f())` key bound by `with`), or in
any multi-command mutation of a project whose `GoodbDatabases` is `Sqlite` alone, the build and `goodb-language-server` warn
with **`ORM585`**, naming the first command that would stay. A single command never warns, even when Goodb makes several
statements of it, nor does a mutation containing `atomic(mode: "checkpoint")` (which already refuses running outside a
transaction). The build cannot see a transaction opened by the caller, so the warning still appears if you always call the
mutation inside one: wrap the commands in `atomic { … }` (which costs nothing inside a transaction of the session), or
silence the warning on purpose in the `.csproj` with `<NoWarn>$(NoWarn);ORM585</NoWarn>`.

## All Or Nothing: `atomic`

A block is never half saved: a failure of the database, a row that does not come (a trigger that turns an `insert` into
nothing), a [converter](custom-types-and-database-features.md#types-of-your-own-in-c) of yours that throws and a cancellation undo all of it.

| Mode | Without a transaction | Inside a transaction of the session |
| --- | --- | --- |
| `atomic` (`mode: "transaction"`) | **Sent:** `BEGIN` with the statements, `COMMIT` after their answers were read. **A failure:** nothing of the block is kept. | **Sent:** the statements alone, as part of your transaction. **A failure:** `CommitAsync` of your transaction throws, and nothing of it is kept. |
| `atomic(mode: "checkpoint")` | **Sent:** nothing. **It is refused** with `InvalidOperationException` before any statement of the mutation, also one outside of the block. | **Sent:** `SAVEPOINT` with the statements, `RELEASE` after their answers were read. **A failure:** the block alone is undone and the call throws; your transaction goes on and **can still be committed**. |

- **Inside a transaction, nothing is saved before you commit it.** That the call returned says only that the block has
  not failed.
- `COMMIT` and `RELEASE` are a round trip after the answers. Without a transaction a block takes one round trip more than its
  statements; a `"checkpoint"` takes one more too.
- What stands outside of the block is not undone by it, and follows the rules above. Inside your transaction, a failure
  there forbids the commit, a `"checkpoint"` block that already ran included, whether the database refused a statement or
  C# found it after one ran: an `update` or a `delete` with `returning one` in a `with` that matches no row, an `insert` that a
  trigger turned into nothing, or a key of another owner in a binding.
- In a [transaction of your application](#in-a-transaction-that-is-already-open) Goodb cannot forbid the commit, so both
  modes set a savepoint: a failure undoes the block, and your transaction goes on.
- A savepoint that cannot be rolled back keeps nothing: the commit stays forbidden, and a transaction of your application
  is ended, as [described below](#in-a-transaction-that-is-already-open).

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
  The exception is a failure inside an [`atomic(mode: "checkpoint")`](#all-or-nothing-atomic) block, which is undone alone.
- A few calls throw before anything is sent, and leave the transaction as it was, able to commit: a negative `skip` or
  `take`, and a date and time of the wrong kind passed to a mutation of several commands, which is checked before its first
  statement. A mutation that throws after a statement of it ran forbids the commit, also when no statement failed: an
  `insert` that a trigger of the database turns into nothing lacks the row it has to give.
- A `returning` that finds no row is not a failure: it gives an empty list, or `null` with `one` ([Returning](mutations.md#returning)).
- After the transaction ends, the session goes back to one commit per unit, and can begin another transaction.
- The units of a [group](advanced-units.md#groups) take part like any other: `session.Todos.Create(…)` and
  `transaction.Session.Todos.Create(…)` both run inside the transaction.
- A query that [locks rows](shapes-joins-and-subqueries.md#row-locks) runs only inside a transaction, and holds them until it ends.

### Several Reads Of One Moment, And Reading Alone

Give `BeginTransactionAsync` the options of the transaction. `IsolationLevel` is that of `System.Data`:

```csharp
await using var transaction = await session.BeginTransactionAsync(
    new SessionTransactionOptions { Isolation = IsolationLevel.RepeatableRead, IsReadOnly = true },
    cancellationToken);

var orders = await session.OrdersOf(customerId);
var payments = await session.PaymentsOf(customerId); // of the same moment as the orders

await transaction.CommitAsync(cancellationToken);
```

- `Isolation` is `ReadCommitted`, `RepeatableRead` or `Serializable`; any other is an `ArgumentException`. Left out, the
  transaction has the level of one without options.
- **PostgreSQL**: with `ReadCommitted`, its default, each query sees what was committed before it began. From `RepeatableRead` on, all see the
  moment of the first query. The level travels with the first statement and adds no round trip.
- **SQLite**: a transaction is serializable, which meets each of the three.
- `IsReadOnly = true` has the database refuse every write with the exception of the driver: `PostgresException` with `SqlState`
  `25006`, `SqliteException` with error code 8. As after any call that fails, the transaction cannot be committed then. On
  PostgreSQL it costs one round trip when the transaction begins, and refuses a query that
  [locks rows](shapes-joins-and-subqueries.md#row-locks) too; SQL of your own can still write a temporary table. On SQLite such a transaction
  [does not take the write lock](#locks-and-waiting-on-sqlite).
- Under `RepeatableRead` and `Serializable`, PostgreSQL may refuse a statement or the commit because of what another
  transaction did: `PostgresException` with `SqlState` `40001`. Goodb tries nothing again. Roll back and run the whole unit of
  work again.
- Session values, policies, `atomic` blocks and savepoints work as in any other transaction. `JoinOrBeginTransactionAsync`
  takes no options, and neither does a session over [a transaction of yours](#in-a-transaction-that-is-already-open): who
  began it chose.

### A Commit That The Database Refuses

A foreign key with [`@checked_at(commit)`](references-and-collections.md#foreign-keys) is checked by the commit, so a
commit may fail after every call went well. It is the same on both databases:

- `CommitAsync` throws the exception of the driver, a `DbException`: `PostgresException` with `SqlState` `23503`, or
  `SqliteException` with `SqliteExtendedErrorCode` 787 (`FOREIGN KEY constraint failed`, which does not say which key).
- **The transaction has ended, and nothing of it is kept.** SQLite itself leaves it open after such a commit; Goodb
  rolls it back, so that no lock stays. It cannot be corrected and committed again: a second `CommitAsync` throws
  `InvalidOperationException`. The session stays usable. Begin another transaction and run the whole unit of work again.
- An `atomic` block without a transaction fails the same way, from the call of the mutation. Inside a transaction of the
  session, what the block left is checked by the commit of the transaction.
- Without a transaction, the call that wrote the row throws, and nothing of its statement is kept. A call that gives
  rows throws too, after the last one.
- **A transaction of your application** is committed by you. On SQLite it is still open after a commit that fails: roll
  it back, or write the row that lacks and commit again. PostgreSQL has rolled it back.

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

## In A Transaction That Is Already Open

An application that adopts Goodb step by step has units of work that other code opens. Give the session the connection and the
transaction, and Goodb writes in them:

```csharp
await using var connection = await dataSource.OpenConnectionAsync();
await using var transaction = await connection.BeginTransactionAsync();

await using (var session = GoodbPostgres.CreateSession(connection, transaction))
{
    await session.CreateOrder(orderId);
}

await using var audit = new NpgsqlCommand("INSERT INTO audit (order_id) VALUES ($1)", connection, transaction);
audit.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = orderId });
await audit.ExecuteNonQueryAsync();

await transaction.CommitAsync(); // both, or neither
```

`GoodbSqlite.CreateSession` takes a `SqliteConnection` and a `SqliteTransaction`. Both take the options of their provider (`PostgreSqlOptions`, `SqliteOptions`), as for
[logging the SQL](#logging-the-sql).

- **The connection and the transaction stay yours.** Disposing the session closes and disposes nothing that it did not begin, and
  Goodb never commits or rolls back your transaction. What the session wrote is kept or dropped when you end it. The one
  exception is a unit that cannot be rolled back alone, described below: Goodb then ends the transaction, with nothing saved.
- `BeginTransactionAsync` throws `InvalidOperationException` on such a session. It could not keep its promise: nothing stops you
  from committing a part that was left without commit.
- A query that [locks rows](shapes-joins-and-subqueries.md#row-locks) locks them in your transaction, until you end it.
- `JoinOrBeginTransactionAsync`, and so every [`atomic`](#all-or-nothing-atomic) block, sets a **savepoint**. A block that fails
  leaves nothing, and your transaction goes on, on PostgreSQL too. A command outside of a block sets none, unless Goodb
  makes several statements of it. When you use it yourself, everything that runs on the connection until its commit,
  your own statements included, is undone if you leave it without one.
- **End a unit after your readers.** PostgreSQL takes no rollback while one runs, and a commit of yours would then keep the
  work of the unit. So Goodb **closes your connection** when a unit is left, or committed, while a reader of yours runs:
  nothing of the transaction is saved, and your next statement or commit throws. The same happens when a savepoint of yours
  took that of the unit with it (on SQLite, the whole transaction is rolled back). `CommitAsync`, `RollbackAsync` and
  disposing the session say so with `InvalidOperationException`; leaving an `await using` unit is silent, and your commit
  is what fails. Run the whole unit of work again.
- Any other statement that fails does what it does to the driver: PostgreSQL refuses every following statement until you roll
  back (error `25P02`), SQLite undoes that statement alone, unless a conflict clause ends the transaction.
- Settings of the transaction, as `set_config('app.tenant', 'acme', true)`, apply to the queries of Goodb, row level security
  included.
- A session over a connection sends no **session values**. Without them, tables with a [policy](multi-tenancy.md) and units that
  read `session.x` are refused before anything is sent. If you set the values in your transaction yourself, give them to the
  session, `CreateSession(connection, transaction, new SchoolSessionValues { … })`: Goodb compares the settings in front of each
  statement that depends on them, in the same round trip, and writes none. See [the forms and the
  rules](multi-tenancy.md#over-a-connection-that-sets-the-values-itself).
- Use one session after another, not two at once, and dispose a session before its transaction ends. Npgsql reuses its
  transaction object, so a session kept longer is refused only until the connection begins the next one. For the same
  reason, do not commit your transaction with a unit still open: if you begin another before leaving the unit, PostgreSQL
  takes it for that one, finds no savepoint, and Goodb closes the connection, dropping the new transaction.

Without a transaction, `CreateSession(connection)` behaves as a session of a factory over your connection: each unit commits on its
own, and `BeginTransactionAsync` begins a transaction that the session owns. On PostgreSQL, give the transaction whenever the
connection is in one: Npgsql runs every command in it, and Goodb has no way to ask. SQLite is asked, and refused.

Before anything is sent, the session throws `InvalidOperationException` for a connection that is not open or still runs a reader,
and for a transaction that has ended (or that SQLite itself rolled back). A transaction of another connection is an
`ArgumentException`.

### What the session puts on a SQLite connection

A connection that Goodb did not open gets, once, what its own connections get:

- the collation `goodb_decimal` and the `goodb_*` functions that the generated SQL calls, and `goodb_reader_probe`, by which a
  running reader is found;
- `PRAGMA foreign_keys = ON`, if it is off; it stays on. SQLite ignores the pragma inside a transaction, so a session over a
  transaction of such a connection throws. A connection string with `Foreign Keys=False` is refused.

The functions that your schema declares are yours to register on the connection, as `SqliteOptions.ConfigureConnection` does for a factory, which a session over your connection does not run.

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
- **SQLite** lets a session write, and commit, while it enumerates its own query, but not commit while the rows of a write
  with `returning` are still to be read. Code that relies on it fails on PostgreSQL. While a call that writes outside a transaction, `BeginTransactionAsync` or `CommitAsync` has not ended,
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
- With `IsReadOnly = true` it issues a plain `BEGIN` and takes no write lock: it begins while another session writes, and
  several read at once. Its moment is that of its first read. In the default journal mode a writer cannot commit from that
  read until the transaction ends, so keep it short; with `PRAGMA journal_mode = WAL` the writer commits, and the
  transaction goes on seeing what was there before.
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
| Several reads that need one snapshot | Under PostgreSQL's default isolation each statement already had its own snapshot, so nothing changes. On SQLite the transaction did give one view. Begin one with [`Isolation = IsolationLevel.RepeatableRead`](#several-reads-of-one-moment-and-reading-alone), which gives one view on both. |
