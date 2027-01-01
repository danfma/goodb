# Sessions, Policies And Roles

For who changes a session, a provider or what isolates rows. A mistake here shows the rows of one tenant to another.

## What a session is

- It has no state of entities: no identity map, no tracking ([017](../specs/017-explicit-transactions/spec.md)).
- `IDbSession` is the port of a provider. A new member is forwarded by `LoggedSession` as well, or logging loses it.
- Logging is only in `src/Goodb.Core/Persistence/Logging`, around the provider, which knows nothing of it. Values of
  parameters are private: they are logged only with `LogParameterValues` ([050](../specs/050-sql-logging/spec.md)).

## Transactions

- A provider meets the level of `SessionTransactionOptions` or a stricter one, and has the database refuse the writes: the
  session looks at no SQL to tell a write ([119](../specs/119-transaction-options/spec.md)).
- On SQLite what refuses a write is `PRAGMA query_only`, which is of the connection and not of the transaction. It is
  turned off at each end of the transaction (`GuardedConnection.AllowWrites`), or the next session of the pool cannot
  write, and only where the session turned it on; where it cannot be, the pool is cleared. `BEGIN IMMEDIATE` fails under it, so the transaction is deferred.

## Values of the session

- The values go in front of each statement, in the same round trip (`StatementEnvelope`), and are never left on the
  connection, which goes back to a pool ([041](../specs/041-policies/spec.md)).
- On the connection of the caller Goodb writes no setting. `AppliedSettings` compares what is there in front of every
  statement that depends on it, and is never cached, because the caller may change it between two statements
  ([067](../specs/067-connection-values/spec.md)).
- What the database is asked there (`SessionQuestions`) travels in the batch of the statement, and an answer that is no fails
  a cast. The savepoint around the questions is released **before** the statement: one that writes inside a savepoint takes a
  subtransaction id of the transaction of the caller, and PostgreSQL slows down past 64. The message comes from asking again
  alone, after the savepoint was undone. `ConnectionRoundTripConformanceTests` counts the trips.
- What depends on it is a statement over a table with a policy, and any statement of a unit that binds `session.x`
  (`AdmittedStatement.DependsOnSessionValues`).

- A value is its module **and** its name (`SessionName`), and another module may have the same name for another value. In the model of an
  entity no module means its own, and its own is never written (`SeenFrom`): who looks for a value by the name alone mixes two tenants.
  An entity that takes a trait of another module has it named at the composition (`SessionsOfEntity`), since the text says it nowhere.
- A table asks for the record of **every** module that its policies read (`PolicedTable.Values` and `OtherValues`). The setting of one that
  is missing reads as no value, which a policy with `||` may let through
  ([123](../specs/123-session-of-another-module/spec.md)).

## Policies and roles

- A role that no policy holds (a superuser, `BYPASSRLS`, the owner without `force: true`) is refused, and so is a table
  that has another permissive policy for the role. `PolicyCheck` asks once for each table of a data source, and keeps
  only the answer that the role is held. Over a transaction of the caller's connection it asks in the batch of the statement,
  once for each table of the session. Without a transaction that Goodb knows of it asks alone: the connection may be in one
  that a question that fails would end.
- `RoleGate` asks for the role in the batch of each statement, never cached, so that it follows `SET ROLE`
  ([065](../specs/065-role-policies/spec.md)).
- `to:` policies add rows to the others, since PostgreSQL joins them with `OR`. `RoleAdmission` is the one rule of who
  enters without values, for `Goodb.Core` and for the provider.
- SQLite isolates nothing. It refuses `@policy` (in the build where the project is of SQLite alone, `ORM696`, and else when
  the schema is applied), and runs `@postgres::policy` without isolation. Do not write a test of
  isolation for it, or a guide that promises any.
- A table of the items of a collection has the policy of its owner (`OwnerRowExpr`,
  [048](../specs/048-collection-tables/spec.md)).
- Changes of data in a migration run with `row_security = off`, so that a policy makes them fail and never makes them
  skip rows ([082](../specs/082-forced-policies/spec.md)).

## Locks

A statement that locks rows is refused outside a transaction (`SqlStatement.LocksRows`), since the lock would end
with it. A session of SQLite throws ([059](../specs/059-row-locks/spec.md)).

## SQLite concurrency

- `Microsoft.Data.Sqlite` mutates `SqliteConnection._commands` and `sqlite3_stmt` without synchronization across
  `SqliteDataReader.Read`, `SqliteDataReader.Dispose`, `SqliteCommand.Dispose`, and `SqliteConnection.Close`. If
  `Close()` throws while iterating `_commands`, it skips `_innerConnection.Close()` and `_state = Closed`, leaving the
  connection open and leaked out of the pool. Every streaming step (`StartReading`, `ReadNext`, `FinishReading`) on
  `SqliteSession` therefore runs under `GuardedConnection`'s lock, releasing it between rows so a paused enumeration
  never blocks disposal.
