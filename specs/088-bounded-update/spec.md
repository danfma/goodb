# Feature 088: Bounded `update` (`order by … take … skip locked`)

An `update` chooses a bounded set of rows in one command, so a queue worker claims rows without a separate query or explicit transaction:

```goql
mutation claim_jobs(count: Int, worker: String) {
  update Job j
  where j.status == "ready"
  order by j.run_at
  take count
  skip locked
  set { j.status = "running", j.worker = worker }
  returning j
}
```

## The clauses

- **FR-001**: After `where` on an `update`, each at most once and in this order, may appear `order by <expr> [ascending | descending], …`, `take <int-literal | int-parameter>`, and `skip locked`, followed by `set { … }` and optional `returning`.
- **FR-002**: `order by` and `skip locked` require `take`. `skip <n>` (a row offset) is refused (`ORM650`). `delete` does not take these clauses (`ORM650`).
- **FR-003**: `take` accepts the same integer literal or integer parameter as in a query, throwing `ArgumentOutOfRangeException` before sending anything when a parameter is negative. `when` is not allowed in mutations (`ORM650`). The words `order`, `by`, `take`, `skip`, and `locked` remain free as names.
- **FR-004**: Without `returning`, the result is `ValueTask<int>` (affected-row count), as in every `update`. With `returning`, the result is `ValueTask<IReadOnlyList<T>>` (even for `take 1`), empty when no row matched; the order of the returned list is not guaranteed. A single optional member in `returning` is allowed (not `ORM150`).
- **FR-005**: `take` is refused with `matched by … else insert` (`ORM651`), with an assignment to a collection table (`ORM652`), and on an entity without a primary key (`ORM653`). Inside a `with` binding, a bounded `update` without `returning` binds its `Int` count; with `returning` it returns a list and cannot be bound (`ORM045`).

## PostgreSQL

- **FR-006**: Emits a materialized CTE (`WITH "__chosen" AS MATERIALIZED (SELECT … FROM … WHERE … ORDER BY … LIMIT … FOR UPDATE OF "<alias>" [SKIP LOCKED]) UPDATE … FROM "__chosen" WHERE … [RETURNING …]`), joined by every primary key column with internal `"__k0"`, `"__k1"`, … aliases so `SET` and `RETURNING` stay unambiguous.
- **FR-007**: Without `skip locked`, PostgreSQL emits `FOR UPDATE OF "<alias>"` and waits for locked rows; under `READ COMMITTED`, PostgreSQL re-evaluates `WHERE` after waiting and leaves out a row that no longer matches for the next one that does. Rows are ordered before they are locked, so a row whose `order by` value changed while the statement waited keeps the place that it had.
- **FR-008**: No explicit transaction is required (`PreparedStatement.LocksRows` is `false`), because the lock and update occur in one statement.
- **FR-009**: Runs under the table's row-level security policies and declares `Select` and `Update` in `StatementCommands` for the target table (and `Select` for any table read in `where`/`order by`).
- **FR-010**: Counted `@concurrency` members increment as in any `update`.

## SQLite

- **FR-011**: `take` (with or without `order by`) executes in one statement using the same materialized CTE and `UPDATE … FROM` without `FOR UPDATE`.
- **FR-012**: `skip locked` throws `NotSupportedException` on a SQLite session before sending anything, and fails the build with `ORM654` only in a project referencing `Goodb.Provider.Sqlite` without `Goodb.Provider.PostgreSql`.

## Diagnostics

| Code | Meaning |
| --- | --- |
| `ORM650` | Invalid, misplaced, repeated, or unsupported `order by`, `take`, or `skip locked` on a command (`order by`/`skip locked` without `take`, `skip <n>`, wrong order, duplicate, on `delete`, or in a migration) |
| `ORM651` | `take` combined with `matched by … else insert` |
| `ORM652` | `update` with `take` writing a collection with a table of its own |
| `ORM653` | `update` with `take` on an entity without a primary key |
| `ORM654` | `skip locked` on an `update` in a project referencing only `Goodb.Provider.Sqlite` |
