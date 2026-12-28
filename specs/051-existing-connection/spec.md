# Feature Specification: A Session Over A Connection Of The Application

**Feature Branch**: `051-existing-connection`

**Created**: 2026-12-26

**Status**: Draft

## Context

An application that adopts Goodb step by step has units of work that other code opens. Goodb writes in them, on the same
connection and in the same transaction.

```csharp
await using var session = GoodbPostgres.CreateSession(connection, transaction);
```

## Requirements

### The session

- **FR-001** `GoodbPostgres.CreateSession(NpgsqlConnection, NpgsqlTransaction? = null)` and
  `GoodbSqlite.CreateSession(SqliteConnection, SqliteTransaction? = null)`, each also with the options of its
  provider, `PostgreSqlOptions` and `SqliteOptions` (050), and with session values ([067](../067-connection-values/spec.md)). `SqliteOptions.ConfigureConnection` is of the connections that
  Goodb opens, and is not run on this one. `DangerouslyAllowRoleThatBypassesPolicies` says nothing here without values: a
  table with a policy is refused by FR-015, whatever the role.
- **FR-002** The connection is open and stays the caller's: disposing the session neither closes nor disposes it. A given
  transaction stays the caller's: Goodb neither commits, rolls back nor disposes it. Disposing the session ends what the
  session began, and only that. FR-006a is the one exception to both.
- **FR-003** Sessions are used one after the other over one connection, and one call at a time.

### Transactions

- **FR-004** Without a transaction, the session behaves as one of a factory: each unit commits on its own, and
  `BeginTransactionAsync` begins a transaction that the session owns.
- **FR-005** With a transaction, `BeginTransactionAsync` throws `InvalidOperationException` saying so. Joining was not
  chosen: `JoinedTransaction` forbids the outer commit when it is left without one, and Goodb cannot forbid the commit of a
  transaction of the driver. A part that the code believes rolled back would be committed by the caller.
- **FR-006** With a transaction, `JoinOrBeginTransactionAsync` (which an `atomic` block uses, and a command of several
  statements, [070](../070-atomic-blocks/spec.md); it was every mutation with a `with` block) sets a savepoint,
  `goodb_unit_1`, `goodb_unit_2`, … for the units of a connection. Its commit releases it, and leaving without commit rolls
  back to it. An `atomic` block that fails therefore leaves nothing, and the caller's transaction goes on, on PostgreSQL too.
  Everything that runs on the connection between the two, statements of the driver included, is inside the savepoint. A
  join inside it behaves as `JoinedTransaction`. Disposing the session rolls back a savepoint that is still set, and ends
  the statement of an enumeration of its own that is paused. On PostgreSQL, a savepoint that ends while such an
  enumeration is paused ends it too, and the enumeration throws `InvalidOperationException` when its next row is asked for;
  so it does on a session of a factory. On SQLite, a unit rolled back while an enumeration of a write with `RETURNING` is
  paused is undone, but SQLite keeps its empty savepoint until the transaction ends; a commit of the unit there fails at
  once, for nothing that it could wait for would end the write.
- **FR-006a** A unit that cannot be rolled back is never left for a commit to keep: the transaction is doomed there and
  then, and the call says so. PostgreSQL takes no rollback while a reader of the application runs, and a savepoint of the
  application that took that of the unit with it cannot be undone either; Goodb then **closes the connection**, which saves
  nothing of the transaction. Rolling the transaction back would not do: it ends the reader, and what the application sends
  afterwards would commit on its own. On SQLite, where a reader is no obstacle, a savepoint that is gone makes Goodb roll
  the whole transaction back. `CommitAsync` and `RollbackAsync` of the unit, and the disposal of the session, throw
  `InvalidOperationException` saying that nothing of the transaction was saved; the disposal of the unit does not throw, and
  the commit of the application then does. This is the one case in which Goodb ends what is the application's. A
  transaction that the session began itself on the connection (FR-004), and that PostgreSQL cannot end, closes the
  connection in the same way.
- **FR-007** A single statement that fails does what it does to the driver: PostgreSQL fails the transaction (`25P02`
  until it is rolled back), SQLite undoes that statement alone, unless a conflict clause ends the transaction.
- **FR-007a** A row lock ([059](../059-row-locks/spec.md)) is taken in the caller's transaction and lasts as long as it. One
  taken inside a unit that is rolled back goes with the savepoint. Without a transaction it is refused as on any session,
  and SQLite, which has no row locks, throws `NotSupportedException` with one too.

### What is refused, before anything is sent

- **FR-008** `CreateSession` and every statement and savepoint refuse, with `InvalidOperationException`: a connection that
  is not open; one on which a reader still runs a statement; a given transaction that has ended; on SQLite, a transaction
  that SQLite itself rolled back, and a connection inside a transaction that the session was not given. A transaction of
  another connection is an `ArgumentException`. On SQLite, which runs several statements at once, a reader of the application
  is not seen while an enumeration of the session is paused: the statement then runs beside both.
- **FR-009** PostgreSQL gives no public way to ask whether a connection is inside a transaction, and runs every command in
  the one that it has: give it to the session. Without it, statements run inside it, and `JoinOrBeginTransactionAsync`
  throws what Npgsql throws for a second transaction.
- **FR-010** Npgsql uses one transaction object per connection again and again. So a unit left after the application
  committed its transaction with it open, and began the next one, cannot be told from a unit of that one: its savepoint is
  not there, and FR-006a closes the connection, which drops the new transaction. A session kept after its transaction ended
  is refused, but not once the driver has begun another: dispose a session with its transaction. The driver has one reader
  object per connection too, so an enumeration left from the first transaction, asked for a row once the next one has
  begun, would give a row of what the application reads there, and disposing it would end that reader; so would one of a
  session without a transaction whose connection the application closed and opened again. In the same way, when
  SQLite rolls back a transaction of the session because of a statement of the application, and the application begins
  its own before the session is called again, the session cannot tell the two apart.

### SQLite: what the session puts on the connection

- **FR-011** Once per native connection, what a factory's connection gets: the collation `goodb_decimal`, the functions of
  Decimal, single precision, `Int` range, shared-part mismatch and value collections, all `goodb_*`; and
  `goodb_reader_probe`, by which a running statement is found (SQLite refuses to replace a function while one runs).
  Replacing it makes SQLite prepare the statements of the connection again.
- **FR-012** Foreign keys are enforced: a connection string with `Foreign Keys=False` is an `ArgumentException`; a
  connection with `foreign_keys` off has it turned on, and it stays on. Inside a transaction, where SQLite ignores the
  pragma, that is an `InvalidOperationException`. Nothing else is changed; the functions that a schema declares are the
  application's to register, as it opens the connection.
- **FR-013** A write of its own on a connection without transaction waits for locks as on any session, by
  `Default Timeout`. Inside the caller's transaction there is nothing for Goodb to wait for.

### With the features that came after it

- **FR-015** A session over a connection that is **given no session values** (041) holds none, so a table with a policy, and
  a unit that reads `session::x`, are refused with `InvalidOperationException` before anything is sent, on both databases,
  but for the roles of [065](../065-role-policies/spec.md). Goodb sends no value on a connection of the application, where it
  would stay set in the transaction, for what the application sends afterwards. A session that is given the values that the
  application sets itself, and compares them, is [067](../067-connection-values/spec.md).

### Logging

- **FR-014** The options of 050 apply. A savepoint is not a transaction, so it has its own entries: `SavepointSet` (1017),
  `SavepointReleased` (1018) and `SavepointRolledBack` (1019). A failure or cancellation of one is `TransactionFailed` or
  `TransactionCancelled`.

## Out Of Scope

- A `System.Data.Common` connection of another driver, `System.Transactions`, and a factory over one connection.
- `EnsureCreatedAsync` over a connection.

## Success Criteria

- Statements of the driver and of Goodb in one transaction are kept or dropped together by the caller, on both databases.
- A session of a factory behaves as before, and a query costs what it did. A PostgreSQL transaction allocates one small
  object more.
- The AOT smoke test publishes with a session over a connection in use, with no warning.
