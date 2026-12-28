# Feature Specification: the statements of a `with` block in one round trip

**Feature Branch**: `053-batched-commands`

**Created**: 2026-12-27

**Status**: Implemented

## Context

Every statement of a mutation with a `with` block was sent and awaited on its own, between a begin and a commit: a parent
with two children took four round trips. Spec 017 left this open. There is no new syntax: the generator decides.

This is not a promise of the language. It only makes fewer trips, and the rule below may change.

## The rule

The statements of a mutation are cut, at build time, into **runs**. A run of two or more travels in one batch.

- A statement starts a new run when it needs a value that the database produces in the current one.
- A value that the caller already gave needs nothing from the database, and is bound from where it came: the member that
  a binding gives (the key of an `insert`, or `returning x.member`) was assigned from a parameter, a literal or a value of
  the session. That holds only when all of this does:
  - the column is kept as `Bool`, `Byte`, `Short`, `Int`, `Long`, `String` or `Uuid`, without `@postgres::column_type`,
    so that the database gives back what it was given; and the value is declared with that same type;
  - the value is not of an optional parameter, and the assignment is in no conditional clause;
  - an `insert` with `on conflict` gives the row that is there, so its values are never taken for those of the caller.
- A binding that may give no row (an `update` or a `delete` with `returning`) is the **last** of its run. What follows
  must not run without it: a later statement would fail for another reason, and another exception would be thrown.

So a key that the database generates (`@generated`), a count, a version and a value computed in SQL cut the mutation.

A comparison of shared parts (040) that C# makes after a binding stays there, also when the caller gave the value: made
earlier, it would be thrown in place of the failure of the binding, and would leave the transaction of the caller able to
commit. So its statement starts a run, also when the binding it waits for is of an earlier one, unless both sides turn
out to be the one value of the caller, which cannot differ and is not compared. What was compared before anything is
sent still is.

## What does not change

The result; which exception is thrown, with its constraint and table; the version check of `@concurrency`; cancellation;
what a second call at once gets. (Amended by [070](../070-atomic-blocks/spec.md): a mutation of several commands was all or
nothing here, save for the two failures under [Limits](#limits), and now is so only in an `atomic` block.)

## The port

`IDbSession.ExecuteBatchAsync` takes the statements of a run. `CommitsBatchAsOne` says whether, outside a transaction,
they are one transaction by themselves. The
port has no default members, so a wrapper cannot leave one out unseen; `StatementsInTurn` is what a provider without
batches calls.

- **PostgreSQL** sends one `NpgsqlBatch` with no error barriers, which the server runs as an implicit transaction: no
  `BEGIN` and no `COMMIT` when the whole mutation is one run. With session values (041), their one `set_config` goes
  first in the same batch.
- **SQLite** runs them one after the other, in the transaction of before.

`ISession.ExecuteBatchAsync` is what generated code calls. It begins nothing and sets no savepoint: a block, or a command
of several statements, does so around it (070). The log (050) still has one entry for each statement; in a batch, the time of each
is that of the batch.

## Who holds what

What the application and the generated code hold only gives the result, and what the provider holds only takes the
answer. Neither is a cast away from the other.

- `StatementBatch.AddRow` and `AddCount` return `BatchedRow<T>` (`Value`, `RowsAffected`) and `BatchedCount`
  (`RowsAffected`): structs over the one object that each statement makes, so they cost no allocation of their own.
- That object is a `Goodb.Abstractions.Providers.BatchedStatement`, which only `IDbSession` is given: `Statement`,
  `ReadsRow`, `Read`, `Answer`, `IsAnswered`, `RowsAffected`, `LacksRow`; what wraps a provider reads the last three.
  `StatementBatch` gives no public way to it; `Goodb.Core`, which runs the batch, sees it.
- A statement reaches `IDbSession` as an `AdmittedStatement`: what the build produced (`Prepared`), and what the database
  still has to judge of it (065). It is a struct, so that admitting allocates nothing.

A batch is **sent once**, whatever the answer: also when its first row was not read, when the database refused it, or
when two sessions are given it at once. A new one has to be built. What the session refuses before it sends anything (a
lock outside a transaction) leaves the batch to be run. A refusal of the provider counts as sent, one that stopped short
of the database included (067): the session cannot tell it from a failure after the send.

Once a call took a batch to be sent, `AddRow` and `AddCount` refuse, whether the call is the same one or another: a
statement added then would not be admitted. While a call is adding, no call takes the batch. The default of
`BatchedRow<T>` and `BatchedCount` says that no batch gave it.

`AdmittedStatement` with the statement alone refuses a statement over a table with a policy: who runs one through the
driver port says what is left to the role, with the other constructor.

## Policies

Each statement of a batch is held by the policies of its tables (041, 065) as it is alone:

- the session admits every statement before any is sent, and each is given to the provider with what it leaves to the
  role (`AdmittedStatement.TablesLeftToRole`);
- PostgreSQL sends the session values once, and asks the role once, about every table that any statement leaves to it, in
  front of the first statement. A role that is not let through fails the question, and no statement of the batch runs.
  The message is that of the first such table in the order of the statements;
- in a transaction of the application (051) the savepoint of the question stands around the whole batch, so that the
  refusal leaves the transaction usable;
- over a connection of the application with session values (067), nothing is written: the values are compared once, when
  any statement of the batch depends on them, in one round trip of its own before the batch. One that is missing or
  different refuses the batch, and no statement of it is sent, one that does not depend on them included;
- a failure of a statement is never taken for a refusal.

## Limits

A batch outside a transaction is committed by the server before the client reads the answer. So two things that used to
undo the whole mutation no longer do, as they never did for a mutation of one statement:

- an `insert` that a trigger or a rule of the database makes give no row;
- a failure of C# while it reads a returned row, as a converter (045) that throws.

The exception is thrown as before, also when a later statement fails in the database, and then nothing is kept. Otherwise
what the statements wrote is kept. A transaction of the caller undoes both.
The log (050) ends at the statement that failed: those after it in the batch ran, and have no entry.

Inside a transaction, the statements after such an `insert` have run: when one of them fails too, as for want of the
row, the exception of the database is thrown and not the one of the missing row. Either way the unit cannot commit.

A column of an existing database that changes a value it takes (`char(n)` under a `String` without
`@postgres::column_type`, or a trigger that replaces a key) is given what the caller gave, not what the row holds.

## Out of scope

Batching the statements of several units, and pipelining of queries.
