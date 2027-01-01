# Feature 119: a transaction with an isolation level, and for reading alone

A unit that reads with several queries of one moment had to open the connection and the transaction with the driver, and make a
session over them. Decided by the owner in issue #424. It adds what
[017](../017-explicit-transactions/spec.md) left for later.

```csharp
await using var transaction = await session.BeginTransactionAsync(
    new SessionTransactionOptions { Isolation = IsolationLevel.RepeatableRead, IsReadOnly = true },
    cancellationToken);
```

## What is taken

- **FR-001**: `Isolation` is `ReadCommitted`, `RepeatableRead` or `Serializable` of `System.Data`. Any other is an `ArgumentException`
  that names the three, thrown where the options are made, so no provider ever gets one. Left out, the level is that of a transaction
  without options.
- **FR-002**: `IsReadOnly` has the database refuse a write, with the exception of the driver. No SQL is looked at to tell a write.
- **FR-003**: Session values, policies, `atomic` and savepoints are as in any other transaction.
- **FR-004**: Without options the commands and the round trips are those of before.

## PostgreSQL

- **FR-005**: The level travels with `BEGIN`, which travels with the first statement. `SET TRANSACTION READ ONLY` has one round trip of
  its own when the transaction begins. If it fails, nothing is begun.

## SQLite

- **FR-006**: A transaction is serializable, which meets each level. One that may write is `BEGIN IMMEDIATE`, as before.
- **FR-007**: One for reading alone is a deferred `BEGIN` with `PRAGMA query_only = ON`. It takes no write lock, and cannot be one of two
  that read and then write and block each other, since it never writes. `BEGIN IMMEDIATE` is itself refused under that setting.
- **FR-008**: The setting is of the connection. Each end of the transaction turns it off, and only if the session turned it on. Where
  that is no longer possible, as when the application closed its connection first, the pool of the connection is cleared.

## What it does not do

- `JoinOrBeginTransactionAsync` takes no options, and a session over a transaction of the application refuses them: who began it chose.
- A failure of serialization (`40001`) is the exception of the driver. Goodb tries nothing again.
- There is no new syntax: `atomic` in a `.goql` stays as it is.
