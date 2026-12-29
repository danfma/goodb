# Feature Specification: the block `atomic`

**Feature Branch**: `070-atomic-blocks`

**Created**: 2026-12-27

**Status**: Draft

## Context

A mutation with a `with` block was all or nothing: Goodb began a transaction, or set a savepoint, around statements that
did not travel in one batch. Decided by the owner: Goodb opens no transaction that nobody asked for, and patches nothing
for who goes to the database without one. A script says what has to be all or nothing, with a block.

```goql
mutation place_order(id: Uuid, item: Uuid, note: String) {
  insert Audit a { a.note = note }

  atomic {
    with o = (insert Order x { x.id = id })
    insert Item i { i.id = item i.order = o }
  }
}
```

## The language

- A mutation is a sequence of commands. Each may be bound with `with name = (command)`; the last is not bound and gives
  the result of the mutation. A command that is neither bound nor last runs, and what it returns is dropped.
- `atomic { … }` and `atomic(mode: "transaction" | "checkpoint") { … }` stand where a command stands.
  `"transaction"` is the default. The mode is a text in quotes.
- Inside a block stand bound and unbound commands, and the last is a command. The block gives what that command gives.
- `with total = atomic { … }` binds that value. A name bound inside of a block is not seen after it, and no name is
  declared twice in a mutation.
- There is no `on failure`: a failure always leaves the mutation as an exception. So a block in a block is refused.
- `atomic` is a word only where a command starts and `{` or `(` follows it.

| Diagnostic | Meaning |
|---|---|
| `ORM540` | The mode is not `"transaction"` or `"checkpoint"` |
| `ORM541` | A block in a block |
| `ORM542` | A block in a query |
| `ORM543` | A block that does not end in a command |
| `ORM585` | Warning: a mutation with more than one write command, not all in one `atomic` block, that cannot travel in one round trip (or any multi-command write mutation in a project of the SQLite provider alone) |

## Warning: a mutation that may stay half written (`ORM585`)

`ORM585` is a **warning** reported by the build and by `goodb-language-server` (through `ProjectCheck.Run`):

- **When:** a mutation has more than one command that writes, they are not all in one `atomic` block, and they cannot be
  sent in one round trip on PostgreSQL (as decided by the batching of 053: e.g. a later command needs a value from the
  database such as a `@generated` or `@default(f())` key bound by `with`, follows a binding that may return no row,
  compares a shared part against a binding, writes a table-backed collection or returns rows from a list insert, or
  crosses an `atomic` block boundary). Outside a transaction, the first command stays written when a later one fails,
  whereas the same mutation with caller-supplied keys travels in one batch on PostgreSQL and leaves nothing. In a project
  that references the SQLite provider alone, every mutation with more than one write command not all in one `atomic` block
  warns, because nothing is sent together on SQLite.
- **When not:** a mutation of one command (including one of which Goodb makes several statements, such as a table-backed
  collection or an ordered list insert); commands that only read; a mutation whose write commands are all inside one
  `atomic` block; a mutation that contains an `atomic(mode: "checkpoint")` block (since it already refuses running outside
  a transaction before sending anything).
- **Message:** names the mutation and the first command that would stay, notes that the build cannot see a transaction
  opened by the caller, and states that `atomic { … }` costs nothing inside a transaction of the session.
- **Opting out:** no new syntax; silence it in the project file with `<NoWarn>$(NoWarn);ORM585</NoWarn>`.

## What runs

Outside of a block nothing is opened around several commands: no `begin` and no savepoint, on both databases, however many
round trips a `with` takes. What a statement wrote before another failed may stay when there is no transaction. A
transaction of the caller undoes it, as it does for any two calls.

**One command is all or nothing by itself**, however many statements Goodb makes of it. One `insert` or `update` that
changes a collection with a table of its own (048) takes several, which is of Goodb and not of who wrote it. It joins the
transaction of the session or of its block, where nothing more is sent, or else has one of its own: `BEGIN` with its first
statement and `COMMIT` after the last. In a transaction of the application it is a savepoint. Among several commands
outside of a block, each such command has its own. A command of one statement opens nothing.

**In a transaction of the session, a mutation that throws for what C# finds after a statement of it ran forbids the
commit**, in a block or not, and however its statements were grouped: a command that lacks the row it has to give, a
binding without its row, a key of another owner, a converter that throws while that key is compared. What throws before
anything was sent, as a negative `skip`, leaves the transaction able to commit; so does an `update … returning` that gives `null`, which is
no failure, and a query without `from` that refuses the rows of a function (056). A `"checkpoint"` undoes itself alone.

| Mode | No transaction | Transaction of the session | Transaction of the application (051) |
|---|---|---|---|
| `"transaction"` | `BEGIN` with the statements, `COMMIT` after the answers were read; a failure keeps nothing | part of it, nothing more is sent; a failure forbids its commit | a savepoint; a failure undoes the block, and the application's transaction goes on |
| `"checkpoint"` | refused before anything is sent | a savepoint; a failure undoes the block, the commit stays allowed | a savepoint, as `"transaction"` |

- A block is never half saved: a failure of the database, a row that does not come, a converter that throws and a
  cancellation undo all of it.
- A savepoint that cannot be rolled back leaves the commit forbidden, and in a transaction of the application ends that
  transaction with nothing saved, as in 051.
- `"checkpoint"` is refused (`InvalidOperationException`) at the start of the mutation, before any statement of it, also
  one that stands outside of the block.
- The statements of a block and those outside of it never travel in one batch. Inside a block the rule of 053 holds, so a
  block is one round trip of statements where its `with` was one. On PostgreSQL inside a transaction of the session,
  `RELEASE` travels with the next statement or is released by `COMMIT`; on an existing connection (051) and on SQLite,
  `COMMIT` or `RELEASE` is a round trip after the answers.
- Policies, the role gate and session values (041, 065, 067) hold as before. The log (050) shows the transactions and
  savepoints that are sent.

## The runtime

- `ISession.RequireTransactionForCheckpoint()` refuses a session without one. `ISession.BeginCheckpointAsync()` sets a savepoint in
  the active transaction, as an `ISessionTransaction` whose commit releases it and whose disposal rolls back to it.
- `ISession.ForbidCommit()` is what a generated unit calls before it throws for what it found after a statement ran.
- `IDbSession.SetCheckpointAsync()` gives an `IDbCheckpoint`: a savepoint inside what was begun.
- `ISession.ExecuteBatchAsync` begins nothing. Outside a transaction each statement commits on its own, save for a
  provider whose batch is one transaction by itself (PostgreSQL), of which nothing is promised.

## Out of scope

`on failure`, nested blocks, isolation levels, retries, blocks in queries and in migrations.
