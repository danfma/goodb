# Feature Specification: Upsert

**Feature Branch**: `023-upsert`

**Created**: 2026-12-25

**Status**: Implemented

**Input**: "Two sessions cannot safely insert or update today." The maintainer approved this syntax:

```goodbql
mutation receive_product(id: Int, name: String, unit_price: Decimal, quantity: Int) {
  insert Product p {
    p.id = id
    p.name = name
    p.unit_price = unit_price
    p.units_in_stock = quantity
  }
  on conflict (p.id) update {
    p.unit_price = unit_price
    p.units_in_stock += quantity
  }
  returning p
}
```

## Context

A mutation could insert a row or update one. To do either, it had to know whether the row was there, and another session could create it
between the question and the write.

## Requirements

- **FR-001**: An `insert` MAY be followed by `on conflict (<members>) update { … }` or `on conflict (<members>) ignore`, then by its
  `returning`.
- **FR-002**: The members MUST be exactly the primary key, or the members of one `unique` constraint, of the entity, in any order. A
  reference counts as its foreign key, and it is the columns that the members give that have to be those of the key (040).
  Anything else is a build error that lists the keys that exist (ORM090).
- **FR-003**: So that a reference can be part of a key, `constraint unique on (…)` on an entity MAY name a single reference. It is a
  constraint on the foreign key column.
- **FR-004**: The write MUST be one statement, atomic: `INSERT … ON CONFLICT (…) DO UPDATE SET …` or `DO NOTHING`, on PostgreSQL and on
  SQLite. Nothing is read before it.
- **FR-005**: In the `update` block, `=` takes what an assignment takes in `set`, and `+=` and `-=` add to and subtract from the stored
  value, for the types they accept in `set`. The values of the row are the stored ones, not the ones the insert proposed.
- **FR-006**: The block MUST NOT assign a member of the conflict key (ORM091), MUST NOT be empty (ORM059), and MUST NOT assign a member
  twice (ORM028).
- **FR-007**: A conflict on another unique key is an error of the database, as for a plain `insert`.
- **FR-008**: A `with` binding MAY hold an upsert with `update`, and its value is that of a plain insert. `ignore` in a binding is a build
  error (ORM092), because the value may be missing.
- **FR-009**: `update` on an entity with a `concurrency` member is a build error (ORM094). `ignore` is allowed.
- **FR-010**: These are not supported, and writing them is a build error (ORM093): the previous row (`old`), a condition on the update
  (`where` or `when`), inserting many rows, and `on conflict` after an `update` or a `delete`.

## What the method returns

| Clause | `returning` | Result | Meaning |
| --- | --- | --- | --- |
| `update` | none or `p` | `ValueTask<Product>` | The row as stored, inserted or updated |
| `update` | `{ p.a, p.b }` | `ValueTask<…Result>` | Those members of the row as stored |
| `update` | `p.a` | `ValueTask<T>` | That member of the row as stored |
| `ignore` | none or `p` | `ValueTask<Product?>` | The inserted row; null when a row with the key existed |
| `ignore` | `{ p.a, p.b }` | `ValueTask<…Result?>` | As above |
| `ignore` | `p.a` | `ValueTask<T?>` | As above |

`returning` follows the clause. With `ignore`, `returning p.a` of an optional member is a build error (ORM093): null would not say whether
the row existed.

When `ignore` ends a mutation with `with` bindings, the statements of the bindings are committed even if the last one inserts nothing.

## `concurrency`

A `concurrency` member protects a row from a writer that has not seen its current version. The `update` of an upsert has not seen the row
and cannot say which version it expects, so it would overwrite a change without noticing. It is refused. Use an `update` whose `where`
compares the version. `ignore` never changes a row, so it needs no version.

## Limits

- A `unique` member that is optional never conflicts while it is missing, because NULL is not equal to NULL. Such a row is inserted.
- The conflict key is one of the constraints of the schema. Unique indexes made outside it cannot be named.
- A row cannot be called `excluded` in an upsert with `update`; the database uses that name. With `ignore` it may.
- With a second `unique` constraint, two sessions that insert the same new row together can get a unique violation on PostgreSQL
  (FR-007 applies although the rows are equal), because `ON CONFLICT` watches the named key only. The caller runs the call again.
- SQLite matches no conflict target that names an `INTEGER PRIMARY KEY` beside other columns (`@unique(tenant_id, id)`):
  it reads the name as the rowid, while the index of the constraint holds the column. The statement there targets the
  primary key alone and calls `goodb_unique_violation` when the row it meets differs in another column of the key, so it
  fails as PostgreSQL does. The function is of the provider: a statement copied out of a migration script needs it.
- A key is known by the columns that its members give (040): where `venue` holds `buffet`, `(s.venue, s.name)` and
  `(s.buffet, s.venue, s.name)` name `@unique(buffet, venue, name)` alike, and the block assigns none of those columns.
- Outside the scope: the previous row, a condition on the update, many rows in one statement, and telling an insert from an update.
