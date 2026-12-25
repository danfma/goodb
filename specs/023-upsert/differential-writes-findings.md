# Differential testing of writes

Findings on `023-upsert` at `8bf321c`. Each case was run on PostgreSQL 16 and on SQLite, and compared with a result computed in
plain C# from the specs and guides. Nothing under `src/` was changed.

The defects D1 to D14 of the hunt over reads are fixed on other branches and are not repeated here.

| Severity | Findings |
| --- | --- |
| Wrong value stored, no error | **W1** |
| A write fails that must not | **W2**, W3 |
| Low | W4 |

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

## W3. Two sessions that upsert the same new row of an entity with a second unique key can get an error on PostgreSQL

```goql
module p;

entity U {
  id: Int { constraint primary; }
  name: String { constraint unique; }
  hits: Int;
}

mutation named(@id: Int, @name: String) { insert U u { u.id = @id u.name = @name u.hits = 1 } on conflict (u.id) update { u.hits += 1 } returning u.hits }
```

Data: an empty table. 8 sessions call `named(n, "n{n}")` at the same time, for 500 values of `n`.

Expected: no error, and `hits` is 8 for every key. PostgreSQL: 92 of the 4000 calls fail with `23505 duplicate key value violates
unique constraint "u_name_key"` (the number varies). The same with `on conflict (u.name)`, where the errors name `u_pkey`.

Breaks the guide, "Upsert": "two sessions that run it for the same key do not lose each other's changes and neither gets an error."
One session alone never fails here: the two keys always name the same row. FR-007 ("A conflict on another unique key is an error of
the database, as for a plain `insert`") is about a row that differs.

`ON CONFLICT` of PostgreSQL arbitrates on the index it names only, so a concurrent insert can be caught by the other one first.
SQLite has one writer at a time and does not show it. Either the guide says that the promise holds for an entity with one key, or
the caller is told to run the call again.

## W4. A `returning` that matches no row throws, and the caller's transaction still commits (low)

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

## Open questions (no sentence of a spec or guide settles them)

- **`returning` on an `update` or `delete` that matches no row** throws `InvalidOperationException`, "The command returned no row". The
  count form returns 0. No sentence says which the `returning` form does.
- **`returning` on an `update` or `delete` that matches several rows** changes all of them and returns one, the first the database
  sends, without a sign. In a `with` binding, `returning x.member` then holds the value of an arbitrary row.
- **A `Double` or `Float` NaN**: PostgreSQL stores it, the SQLite driver refuses it ("Cannot store 'NaN' values").
- **Text that PostgreSQL refuses**: a NUL character is stored by SQLite and refused by PostgreSQL. An unpaired surrogate (`'\ud800'`)
  is refused by PostgreSQL (`EncoderFallbackException`), and SQLite stores U+FFFD in its place without an error.
- **`-0.0`** is read back as `0.0` from SQLite.
- **The scale of a `Decimal`** is not kept on SQLite: `1.50m` is read back as `1.5`, and `100m` as `100.0`. The values are equal, their
  texts are not.
- **A `with` block cannot end in a `select`.** 003 FR-017 and FR-021 describe a terminal `select` that composes the result from the
  bound names; the parser expects `insert`, `update` or `delete`, and the guide describes no such form.

## What was generated and found nothing

A seeded Python script (about 550 lines, with a C# harness of about 200) writes, per batch, 100 to 160 mutations over three entities:
a team, an item with every scalar type required and optional, two references to the team and unique keys over two members (one of
them with optional members), and a label with a text key. It was written to hunt and is not committed.

- Each mutation is an `insert`, an upsert (`update` or `ignore`, on each key), an `update` or a `delete`, after zero to three `with`
  bindings that hold a key, a member or a count and are used by later statements. Values are literals, parameters, computations,
  choices, `??` and bindings; members are left out; assignments swap members and use `+=` and `-=`; conditions reach through a
  reference; `returning` takes each form.
- For each mutation the script also writes the same change in plain C# over in-memory tables, with the unique keys, the foreign keys
  and the `check`.
- A sequence is 10 to 30 writes with arguments from small pools (repeated keys, empty text, extreme dates), some inside a
  transaction of the caller that is committed or rolled back. After each write, the result and the whole content of the three
  tables are compared on PostgreSQL, SQLite and the model. A write the model says must fail has to fail and leave nothing.
- About 20 batches, more than 150,000 writes. The only differences were the documented rounding of `Decimal` division and of
  computed values, which the model then took in. The last ten batches (about 115,000 writes) found nothing.
- Outside the generator, by hand: the round trip of extreme values of every type (parameter, binding, upsert, copy by `update`), a
  missing value of every type passing through a binding, conflict keys written in different forms (`Decimal` scale, `DateTime`
  below a microsecond, `std::now()`, `Uuid` case, `-0.0`), inherited and composite keys, two modules with one entity name, a
  `concurrency` member, and several sessions at once (W2, W3).
- Not covered: `std::now()` and `Json` in the random sequences, sessions at once mixed with random writes, and custom naming
  conventions.

The cases that pass and had no test are in `LedgerWriteConformanceTests` (module `ledger`), on both databases: two members that
trade places in `set` and in the `update` of an upsert, a `+=` that reads a member assigned in the same `set`, a missing member of
a conflict key, a `Decimal` conflict key of another scale, and a missing binding value inside `??`.
