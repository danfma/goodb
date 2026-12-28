# Feature Specification: Explicit Transactions

**Feature Branch**: `017-explicit-transactions`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: User description: "o uso da transação é algo explícito ao usuário, mas transparente quanto ao uso pelo Dev. Se eu
quero uma transação, eu irei criar uma e cuidar de quando ela será finalizada, mas as demais chamadas dentro do escopo dessa
transação deveriam estar transparentes a essa. Outra opção seria fazer o objeto da transação carregar o objeto da sessão."

## Context

Every session used to begin a transaction when it opened. Ending it cost one extra round trip even for a single read, which was
the whole gap between Goodb and Dapper on PostgreSQL. The in-memory SQLite benchmarks could not show it: they have no network,
and Dapper was given a transaction too.

## Requirements

- **FR-001**: Opening a session MUST NOT begin a transaction. Outside a transaction, each unit commits on its own.
- **FR-002**: `session.BeginTransactionAsync()` MUST return an `ISessionTransaction`. Until it ends, every call on that session
  runs inside it, with nothing passed to the calls.
- **FR-003**: The transaction MUST expose its session (`transaction.Session`), so code can receive the transaction alone, and two
  transactions stay apart by using two sessions.
- **FR-004**: Disposing a transaction, or its session, without a commit MUST roll back.
- **FR-005**: A session has at most one active transaction. Beginning another MUST fail with an actionable message.
- **FR-006**: After a statement fails inside a transaction, committing it MUST throw, on every provider. PostgreSQL answers such a
  `COMMIT` with a rollback that the driver reports as success, so the caller would otherwise believe the work was saved.
- **FR-007**: A unit with several statements (a `with` block) MUST stay all-or-nothing: it joins the active transaction or
  runs in one of its own (`JoinOrBeginTransactionAsync`). (Amended by [070](../070-atomic-blocks/spec.md): that holds for
  one command, and for the commands of an `atomic` block. Several commands outside of one are committed one by one.)
- **FR-008**: Leaving a joined transaction without committing it MUST make the outer transaction impossible to commit, and
  committing a joined transaction whose outer one can no longer be committed MUST throw.
- **FR-009**: A session MUST NOT cache entities: every read goes to the database, so a session never serves a row older than
  its own writes or one that was rolled back. Guarding against other sessions' writes stays with concurrency tokens (spec 002
  FR-011). (Amended 2026-12-24. It first required clearing the identity map of spec 002 FR-010 at each
  transaction boundary; outside a transaction the map still served values older than the session's own writes, so it was removed.)
- **FR-010**: `ISession.CommitAsync` and `ISession.RollbackAsync` MUST be removed, not kept as no-ops: a call site written for the
  old semantics has to fail to compile.
- **FR-011**: A benchmark suite MUST compare Goodb with Dapper and EF Core on a real PostgreSQL, with plain Npgsql as the floor for flat
  reads.

## Decisions

### The session is the scope, not an ambient `AsyncLocal`

The session already owns the connection, and a PostgreSQL transaction belongs to its connection, so the session is enough to make
the transaction transparent. An `AsyncLocal` was considered and rejected:

- A value set inside an awaited `async` method does not flow back to its caller, so `await BeginTransactionAsync()` could not
  set it without a special synchronous entry point.
- It flows into parallel work (`Task.WhenAll`), where several calls would use one connection at the same time.
- With two factories or two transactions, the code would no longer show which one a call runs in.

### Removal without a deprecation period

The constitution asks for one MINOR release of deprecation before a removal. Goodb has never been released, and the old members
could not keep their meaning beside the new default, so they were removed directly. The migration path is in
`docs/guides/sessions-and-transactions.md`.

## Compatibility

Breaking (MAJOR): public API (`ISession`), semantics of a session, and generated code for `with` blocks. The provider ports
(`IDataSource`, `IDbSession`) keep their signatures.

One change compiles silently: a repeated `GetAsync` for the same key used to return the first instance without a round trip, and
now reads the row again.

## Out of scope

- Sending the statements of a `with` block in one batch, which would remove most of its remaining round trips.
- Isolation levels, savepoints, and running on a connection supplied by the application. All can be added later.
