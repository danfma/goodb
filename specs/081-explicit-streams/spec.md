# Feature Specification: A Result Is What The Unit Says: `stream`, And An Insert That Counts

**Feature Branch**: `081-explicit-streams`

**Created**: 2026-12-28

**Status**: Draft

**Amends**: [003](../003-linq-dql-grammar/spec.md) (FR-008, SC-003), [055](../055-records/spec.md) (FR-014)

## Context

Two results of today come without being asked for, and both have a cost that the unit does not show.

- **Every `query` with `from` is a stream.** It holds the connection until its last row, lets no other command of the
  transaction run meanwhile, may fail in the middle, and is sent again each time it is enumerated. Most callers want a
  list.
- **A plain `insert` without `returning` gives the whole entity.** 003 said its key, the code gives the row, a binding
  of a `with` gives the key and an insert from a list the count. The row is read back column by column for callers
  that drop it.

## `stream`

```goql
query books_by_price() {
  from b in Book order by b.price select b
}

stream query all_books() {
  from b in Book order by b.id select b
}
```

- **FR-001**: A `query` with `from` gives `ValueTask<IReadOnlyList<T>>`. It is sent when it is called, every row is
  read before it completes, and no row gives an empty list, never `null`. A failure at any row is that of the call.
- **FR-002**: `stream query` gives `IAsyncEnumerable<T>`, as every query with `from` does before this. Nothing is sent
  until it is enumerated, and each enumeration sends it again.
- **FR-003**: `stream` stands before `query` or `mutation`, at the level of a module and in a `group`. It is a word
  only there: a member, a parameter or a unit may be named `stream`.
- **FR-004**: `stream` where there are not many rows to give is `ORM584`: a query without `from`, a mutation whose
  result is not that of an insert from a list with `returning`.
- **FR-005**: Nothing of the SQL changes, nor the round trips, `into`, optional filters, row locks, policies and
  session values. A list is read without boxing and with no copy of its rows.
- **FR-006**: `QueryAsync`, which takes SQL written in C#, stays a stream: its type is in sight where it is called.
- **FR-007**: The log (050) times a list from the call to its last row.

### `stream mutation`

- **FR-008**: An insert from a list with `returning` may be a `stream mutation`. **It writes when it is enumerated,
  and not when it is called.** Whoever does not enumerate it writes nothing, and the XML documentation of the method
  says so.
- **FR-009**: It is enumerated once. A second enumeration throws `InvalidOperationException` before anything is sent,
  since it would write again.
- **FR-010**: Leaving the enumeration early undoes nothing: the statement has run whole.
- **FR-011**: Where the mutation has a transaction of its own, or takes more than one statement, its rows are read
  before the commit and given after it (055 FR-019). It is a stream then in its type alone, and the guide says it.

## An insert that counts

- **FR-012**: Without `returning`, every command gives the number of rows that it wrote: `ValueTask<int>`. For a plain
  `insert` it is new; for `update`, `delete` and an insert from a list it is as before.

| A plain `insert` without `returning` | Before | Now |
| --- | --- | --- |
| alone | the entity | `1` |
| `on conflict … update` | the entity | `1` |
| `on conflict … ignore` | the entity, or `null` | `1`, or `0` where the row existed |

- **FR-013**: Its SQL has no `RETURNING`. So PostgreSQL asks a plain one, without `on conflict`, for no right to
  `SELECT`, and applies no policy of `SELECT` to the new row.
- **FR-014**: In a `with`, a binding of an `insert` without `returning` stays the primary key of the row: there it is
  a name of the row that was written (`p.author = u`), and not a result.
- **FR-015**: A key that the database makes is asked for: `returning u.id`. The build says nothing where it is not.

### Measured

PostgreSQL 17 on the same machine, Npgsql 9.0.3, an insert of 9 columns in a transaction that is rolled back, on a
busy machine, the forms one after the other in turn. Medians, over an insert that returns nothing:

| | Nothing | `returning` the id | `returning` the row |
| --- | ---: | ---: | ---: |
| PostgreSQL, small row | 228 µs | +1 µs | +45 µs |
| PostgreSQL, small row, prepared | 107 µs | +4 µs | +12 µs |
| PostgreSQL, with a text of 4 KB | 367 µs | +5 µs | +61 µs |
| PostgreSQL, with a text of 4 KB, prepared | 219 µs | +14 µs | +41 µs |
| SQLite in memory, small row | 10 µs | +4 µs | +8 µs |
| SQLite in memory, with a text of 4 KB | 17 µs | +7 µs | +13 µs |

The driver was called without Goodb. The key costs next to nothing, so speed does not choose between it and the count:
one rule for every command does, and what is wanted back is written.

## What breaks, and the way over

Every caller of a query with `from`, and every caller that uses what a plain insert gives, stops compiling:
`await foreach` does not take a list, and an `int` has no members. A caller that drops the result of an insert sees
nothing.

- **FR-016**: A converter in `tooling/`, as that of 028, rewrites the `.goql` files of a project so that its C#
  compiles as before: `stream` before each query with `from`, `returning x` in each plain `insert` that ends a
  mutation without one. It changes nothing else, writes nothing in a file that it cannot read, and run again changes
  nothing. A project takes the words out where it wants the new results.
- **FR-017**: The two changes go out in one version.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM584 | `stream` over a unit that does not give many rows |

## What has to be proved

A list and a stream of the same query give the same rows on both databases; a list lets the next command of the
transaction run, and a stream that is open does not; a failure at the third row fails the call of a list; a
cancellation; a `stream mutation` that is not enumerated, enumerated twice, and left early; an insert under a role
without `SELECT`; the converter over the schemas of the tests, whose C# compiles unchanged.

## Out of scope

A stream as the input of an insert, `stream` in a nested collection, a query that gives one row or none by its type.
