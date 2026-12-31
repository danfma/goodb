# Feature 110: functions that return nothing, called alone in a mutation

A function of the database that gives nothing can be declared, and its call is a command of a mutation (#295).

```goql
function lock_key(key: Long) = postgres::"pg_catalog.pg_advisory_xact_lock", sqlite::"lock_key"

mutation charge(id: Long, amount: Decimal) {
  atomic {
    lock_key(id)
    update Account a where a.id == id set { a.balance = a.balance - amount }
  }
}
```

```sql
BEGIN
SELECT "pg_catalog"."pg_advisory_xact_lock"($1)
UPDATE "shop"."account" SET "balance" = "balance" - $1 WHERE "id" = $2
COMMIT
```

There is no `call`, and no other new word. What gives nothing exists already as `refresh` of [099](../099-views/spec.md),
whose part 3 (#276) comes first: a call follows its rules.

## Decided

- **A lock of a transaction, called where there is none, throws before anything is sent**, as a query with `for update` does
  (FR-020). PostgreSQL lets such a lock go at once, with no word: after the call, the connection held no lock, and a
  mutation would look protected and not be. The build cannot refuse it, since the caller may have opened a transaction. It
  costs two names of PostgreSQL in the language. It does not see a function of the user that takes the lock inside, and the
  guide says so.

## The declaration

- **FR-001**: `function f(…) = "…"` without a type declares a function that gives nothing. Parameters, names of databases and
  `ORM371` are those of every function of the database.
- **FR-002**: The absence of a type is read by what follows it. This takes the place of the last sentence of FR-002 of
  [103](../103-functions-in-goodbql/spec.md), which keeps the type required before `=`:

  | Written | Gives | Is |
  | --- | --- | --- |
  | `function f(x: Long): Long = "…"`, or with `{ … }` | A `Long` | An expression |
  | `function f(x: Long) { … }` | The type of its body, which the build finds | An expression |
  | `function f(x: Long) = "…"` | Nothing: the build cannot ask the database | A command |

- **FR-003**: What the database gives is not read, whether it is `void`, a value or rows. A type that is written for a `void`
  stays an error when it is read: Npgsql reads `void` neither as null nor as a `String`.

## The call

- **FR-010**: `f(…)` or `module.f(…)` stands where a command of a mutation does, also in `atomic`. Its arguments are held to
  `ORM373`, and are what a value of an `insert` may be: parameters, session values, names of `with`, literals, `now()`, and
  calls that give a value.
- **FR-011**: It is a statement of its own, sent at its place. It goes in the batch of the others, and starts another one
  where it needs a value that the database gave. It is **never written in a `WITH` of SQL or in the `SELECT` of something
  else**: PostgreSQL did not run it in the one, and read the data before the lock in the other.
- **FR-012**: The mutation gives what its last command that gives something gives, and a `with` over a block takes the same.
  One that has only calls gives a `ValueTask` without a value. The driver counts -1 rows for a call, which no count shows.
- **FR-013**: A call counts as a write for `ORM585`, since it may be one. For policies it names no table, as any other call.
- **FR-014**: What a function raises reaches the caller as the exception of the driver, and forbids the commit.
- **FR-015**: A database without a name for it throws `NotSupportedException` before anything is sent, as today. SQLite has
  one writer and needs no lock by key, but the call is not skipped: the application registers a function that does nothing.
  `CreateFunction` takes none without a result: `CreateFunction("lock_key", (long key) => (string?)null)`.
- **FR-020**: A call of `pg_advisory_xact_lock` or of `pg_advisory_xact_lock_shared` needs a transaction: an `atomic` around
  it, or one of the session, the one that came with its connection included. Where there is none the mutation throws
  `InvalidOperationException` before anything is sent, its other commands included, and the message says to write `atomic`
  or to begin a transaction. The names are read from the declaration, for PostgreSQL, with `pg_catalog.` before them or with
  no schema: one of another schema is a function of the user. A batch does not count as a transaction. On SQLite nothing is
  asked.

## What is refused, at build

| Written | What the error says |
| --- | --- |
| `next_number()` alone, which gives a `Long` | Nothing would read its value: use it, or declare the function without a type where it does not matter |
| `net(a, b)` alone, a function with a body | It only computes, so alone it does nothing: remove the call |
| `lock_key(x)` in a `where`, a `select`, a value, an argument, a body, a `check`, a policy, an index or a `@default` | It is declared without a type, so it gives nothing: write the type if the database gives a value, or call it alone in a mutation |
| `with l = (lock_key(x))`, or a block that has only calls | It gives nothing to hold: write the call without `with` |
| `lock_key(x)` alone in a `query` | A query only reads: call it in a mutation |
| In a data statement or a `create function` of a `.goml` | A migration calls it in a `sql` block |

## What came of each case

PostgreSQL 16.14 and 17.12, with Npgsql 9.0.3; SQLite with Microsoft.Data.Sqlite 10.

| Case | Result |
| --- | --- |
| `SELECT` of a `void` | One row of type `void`, not null for the reader. `ExecuteNonQuery` gives -1 |
| In a batch of Goodb before a row that is read and an `update` | Both answers are right; the count of the call is -1, on both databases |
| Lock, then `update … where balance >= 95`; another session holds the lock, writes 90 and commits | The second waits in `Lock:advisory` with no lock on the table, then sees 90 and writes 0 rows. In a batch and one by one |
| The lock outside of a transaction, one by one, as SQL alone | At the `update`, 0 locks are held. So FR-020 |
| The same in one batch | 1 lock is held: a batch is a transaction by itself. Goodb promises nothing of it (070), so FR-020 throws here too |
| In a `WITH` of the `update`; in the `SELECT` that reads the balance | It is not in the plan, and a function that writes wrote nothing; it read 100, and 90 was committed |
| `REPEATABLE READ`, in a transaction of the caller | The `update` fails with `40001`: its snapshot is older than the lock |
| `update`, then a call, then `update` | The call sees the row of the first, and the second sees what the call wrote |
| A rollback to a savepoint set before the lock | The lock is let go |
| A null key | **No lock and no error**, since the function is strict. So declare `Long` and not `Long?` |
| `pg_notify` twice with one text, then with another | One of the first, one of the second, after the commit; none after a rollback |
| A call with the generated key of an `insert` before it | It arrives, after the commit |
| A function that raises, after an `insert` | `P0001`, and in one batch nothing stays. SQLite: `SQLite Error 1: 'closed'` |
| A `PROCEDURE` | `42809: proc(integer) is a procedure`, from the call and from the `PREPARE` that `status` sends |
| `migration create`; `status` | Writes nothing, as for every function that no default or index calls. `status` resolves a `void` and names one that is missing |

## What proves it

- **SC-001**: Two sessions show that the `update` after a lock waits for it, in `atomic` and in a transaction of the caller.
- **SC-002**: On both, a mutation gives the same with a call before, between and after its commands as without it.
- **SC-003**: The method of a mutation that has only calls is a `ValueTask`, and no count is ever -1.
- **SC-004**: A function that raises in an `atomic` leaves nothing, on both.
- **SC-005**: Each row of what is refused has a test of its message and place. `create` writes nothing, and `status` names a
  function that is missing.
- **SC-006**: Outside of a transaction each of the two locks throws and nothing is sent, also where another command stands
  before it. In an `atomic`, in a transaction of the caller and in one that came with the connection it is taken.

The guide shows the lock in an `atomic`, says that it throws where there is no transaction, and warns of the null key and of a
function that takes the lock inside.

## Out of scope

`procedure` with `CALL`, kept in #295 for a real case; a function that gives rows; a call for each item of a list, as the
language has no command that repeats and `from item in list` is of an `insert` alone; and a call in a query.
