# Differential testing of writes

Findings on `023-upsert` at `8bf321c`. Each case was run on PostgreSQL 16 and on SQLite, and compared with a result computed in
plain C# from the specs and guides. Nothing under `src/` was changed.

The defects D1 to D14 of the hunt over reads are fixed on other branches and are not repeated here.

| Severity | Findings |
| --- | --- |
| Wrong value stored, no error | **W1** |
| A write fails that must not | **W2** |
| Low | W3 |

## W1. `+=` and `-=` store a `Byte` outside its range on PostgreSQL, and the table can no longer be read

```goql
module p;

entity A {
  id: Int { constraint primary; }
  n: Byte;
}

mutation add(@id: Int, @n: Byte) { insert A a { a.id = @id a.n = @n } }
mutation inc(@id: Int, @by: Byte) { update A a where a.id == @id set { a.n += @by } }
mutation dec(@id: Int) { update A a where a.id == @id set { a.n -= 1 } }
mutation upsert(@id: Int, @n: Byte) { insert A a { a.id = @id a.n = @n } on conflict (a.id) update { a.n += @n } returning a.id }
query all() { from a in A order by a.id select a }
```

Data: `add(1, 200)`, `add(2, 0)`, `add(3, 5)`, `add(4, 200)`.

| Call | Expected | PostgreSQL and SQLite |
| --- | --- | --- |
| `inc(1, 200)` | PostgreSQL: the statement fails | 1 row; stores **400** |
| `dec(2)` | the same | 1 row; stores **-1** |
| `upsert(4, 100)` | the same | stores **300** |
| `all()` afterwards | the rows | **`OverflowException`**, for the whole table |

Breaks the guide, "Where The Databases Differ": "Integer beyond the range of its type: PostgreSQL: The statement fails." A `Byte` is a
`smallint` on PostgreSQL with no `check`, so only the range of a `smallint` is enforced. A `Short`, `Int` or `Long` is fine there.

On SQLite the guide says that the value is stored and that reading it fails, so SQLite does what is documented. A
`check (n >= 0 && n <= 255)` in the DDL of a `Byte` column would make both fail at the write.

## W2. On a SQLite file, a write that returns a row fails with `database is locked` without waiting

```goql
module p;

entity C {
  k: String { constraint primary; }
  hits: Int;
}

mutation hit(@k: String) { insert C c { c.k = @k c.hits = 1 } on conflict (c.k) update { c.hits += 1 } returning c.hits }
mutation bump(@k: String) { update C c where c.k == @k set { c.hits += 1 } }
mutation bump_ret(@k: String) { update C c where c.k == @k set { c.hits += 1 } returning c.hits }
query all() { from c in C order by c.k select c }
```

Data: a file database in the default journal mode, two rows. Session A reads `all()` and stops on the first row for one second.
Meanwhile session B writes.

| Call of B | Result |
| --- | --- |
| `bump("a")` | succeeds after about 1 s, when A is done |
| `bump_ret("a")` | `SqliteException` 5 `database is locked`, after a few ms |
| `hit("a")` (upsert) | the same |
| a plain `insert` (it returns the key or the row) | the same |

With no reader, 8 sessions that run `hit` 200 times each on one key get 2 to 6 such errors out of 1600 in most runs. Nothing is
lost: `hits` counts exactly the calls that succeeded. On PostgreSQL, in WAL mode and on a shared in-memory database, no call failed
(6 sessions, 100 calls each).

Breaks the guide, "Upsert": "two sessions that run it for the same key do not lose each other's changes and neither gets an error."

The exception comes from `SqliteDataReader.Dispose` (`SqliteSession.QueryAsync`). Outside a transaction, a statement with
`RETURNING` commits when it is reset, after its rows were read. The driver retries a busy statement while it executes, but not
when it is reset.

The conformance tests of 023 run the concurrent case on PostgreSQL only.

## W3. A `returning` that matches no row throws, and the caller's transaction still commits (low)

```goql
module p;

entity A {
  id: Int { constraint primary; }
  n: Int;
}

mutation add(@id: Int, @n: Int) { insert A a { a.id = @id a.n = @n } }
mutation bump(@id: Int) { update A a where a.id == @id set { a.n += 1 } returning a.n }
```

```csharp
await using var transaction = await session.BeginTransactionAsync();
await session.Add(3, 3);

try { await session.Bump(9); } catch (InvalidOperationException) { } // "The command returned no row."

await transaction.CommitAsync(); // succeeds; row 3 is kept
```

Both databases. The same for `delete … returning`.

Breaks the sessions guide, "Several Units, One Transaction": "If a call fails inside the transaction, `CommitAsync` throws." The
call failed for the caller, but the statement did not fail for the database, so the session does not count it. Nothing is lost or
half written. The same call inside a `with` block does forbid the commit, so the two forms disagree.

No sentence says what `returning` gives when no row matched. See the open questions.
