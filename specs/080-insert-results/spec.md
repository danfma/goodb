# Feature Specification: The Order Of An Insert From A List, And `on conflict … keep`

**Feature Branch**: `080-insert-results`

**Created**: 2026-12-28

**Status**: Draft

**Amends**: [055](../055-records/spec.md) (FR-014), [023](../023-upsert/spec.md)

## Context

Two things that a caller of an `insert` cannot ask for today:

- **Which item gave which row.** The rows of `returning` come in an order that nobody promises. PostgreSQL usually
  gives that of the list, so code that matches by position passes its tests and rests on nothing. SQLite documents the
  order of `RETURNING` as arbitrary.
- **The row that was there.** `ignore` leaves it and gives `null`, so "get or create" takes a second call.

```goql
mutation add_shifts(venue: Venue, shifts: List<NewShift>) {
  insert VenueShift s from row in shifts {
    s.id = row.id
    s.venue = venue
    s.name = row.name
  }
  returning s
  order by row
}

mutation tag_named(id: Uuid, name: String) {
  insert Tag t { t.id = id  t.name = name }
  on conflict (t.name) keep
  returning t
}
```

## `order by` the item

- **FR-001**: After the `returning` of an `insert … from row in list` may stand `order by row`, where `row` is the
  alias of the item. The rows are given in the order in which the list has their items. A record is not a value that
  compares, so ordering by the item can mean nothing else.
- **FR-002**: It is asked for, never given in silence: without it the SQL is that of 055 and the order stays not
  promised.
- **FR-003**: Nothing but the alias of the item is taken: not a member of it (`row.name`), not one of the row
  (`s.name`), no second item and no direction (`ORM578`). The grammar leaves room for them.
- **FR-004**: `order by` without `from … in`, or without `returning`, is `ORM579`.
- **FR-005**: Nobody writes a key for it. Goodb finds the item of a row by the primary key, which it reads with the
  row and does not show where `returning` does not name it. An entity without a primary key is `ORM580`.
- **FR-006**: With `on conflict … ignore` the ignored items give no row, and the others keep their order among
  themselves: row *i* is then not item *i*. With `update` and `keep` every item gives a row, and row *i* is that of
  item *i*.
- **FR-007**: A row whose item is not found (a trigger that replaces the key) is never left out or put somewhere: the
  method throws `InvalidOperationException`, and in a transaction of the session forbids the commit (070).

### PostgreSQL: one statement

```sql
WITH items AS (SELECT … FROM unnest($1, $2, …) WITH ORDINALITY AS i(c0, c1, n)),
     written AS (INSERT INTO … SELECT … FROM items ORDER BY n RETURNING …)
SELECT … FROM written LEFT JOIN items ON … ORDER BY items.n
```

- **FR-008**: The last `SELECT` reads `written`. The table does not show the new rows to the statement that writes
  them.
- **FR-009**: What joins the two:

| The primary key, or a part of it | Joined by |
| --- | --- |
| Assigned in the block, or a default (a function, `session::x`) | The key. A default is computed in `items`, once, and written from there |
| `@generated` | Nothing: `written` is ordered by the generated key, as the numbers are drawn in the order of the insert |
| Any, with `on conflict … update` | The members of the target, since the row that was there has its own key. The block cannot assign them (`ORM091`) |

- **FR-010**: Both sides are of the type of the column (044), and are compared as the column compares.
- **FR-011**: With `update`, an optional member in the target, or a partial unique index as the target, is `ORM582`: a
  `NULL`, or a row outside of the index, conflicts with nothing, so the target does not tell which item it came from.
- **FR-012**: No number of a sequence is drawn by the statement itself: a role that may insert has no right on the
  sequence of an identity column, and would be refused.

### SQLite: one item after the other

- **FR-013**: SQLite takes no `INSERT` in a `WITH`, and gives the rows of `RETURNING` in no promised order. The insert
  of one row runs for each item, in the transaction of the session or in one of its own (070), so that the order holds
  by how it is made. What 055 says of the whole list still holds, and is asked before the first item is written: one
  target twice with `update` is refused, and so is a key of another owner. A failure at any item leaves nothing.

## `on conflict (…) keep`

Not announced: 083 replaces its syntax.

- **FR-014**: `keep` leaves the row that is there as it is and gives it. It changes no value, adds nothing to a
  version, and runs no trigger of `UPDATE`. The result is that of a plain insert and is never `null`.
- **FR-015**: The target is required, as with `update` (`ORM513`): without one there may be more than one row. Its
  rules are those of 023 and 063, `where` included.
- **FR-016**: `returning` is required (`ORM581`), for a list too: without it `keep` would do what `ignore` does. In a
  `with` a binding needs none, and is the primary key of the row, new or kept; `ORM092` stays for `ignore`.
- **FR-017**: The result does not say whether the row was made. Where the caller gives the key, comparing it with the
  one that came back does.

| The row exists | The row | Gives |
| --- | --- | --- |
| `ignore` | is left | `null`; in a list, no row |
| `keep` | is left | the row that exists |
| `update { … }` | is changed | the row as changed |

### Two statements, one round trip, nothing written

```sql
INSERT INTO tag (…) VALUES (…) ON CONFLICT (name) DO NOTHING RETURNING …;
SELECT … FROM tag WHERE name = $2;
```

The `SELECT` has the condition of the index too, where the target is a partial one (063).

- **FR-018**: They travel in one batch (053). The first gives the row that it made; where it made none, the second
  gives the one that was there. The second is a statement of its own, so under `READ COMMITTED` it sees what another
  transaction committed while the first waited for it.
- **FR-019**: Where neither gives a row (it was deleted between the two, or a policy hides it) the method throws
  `InvalidOperationException`. It never gives `null`, and Goodb does not try again by itself (023).
- **FR-020**: Under `REPEATABLE READ` and above, PostgreSQL refuses the race with a serialization failure (`40001`),
  as it does for `ignore`. The guide says it.
- **FR-021**: Over a list, the second statement joins the items to the table by the target, and gives one row for each
  item: one target twice in the list is no error, and gives the same row twice. Its rows are counted; one that lacks
  is FR-019. With `order by row` it orders by the place of the item. A target with an optional member, or a partial
  index, is `ORM582` in a list, for the reason of FR-011: the join would not find the new row. A plain insert takes
  both, by the first statement.
- **FR-022**: On SQLite the two run one after the other, in the transaction of the session or in one of its own.

## Measured, and why not otherwise

PostgreSQL 17 and SQLite 3.51.

| Tried | Seen |
| --- | --- |
| The rows of `RETURNING` over `unnest … WITH ORDINALITY`, 100 000 rows, four forms | None out of its place. An observation, not a promise |
| FR-008 over a cached generic plan, 10 000 rows | 112 ms, against 95 ms with `ORDER BY` in the insert alone; no quadratic join |
| FR-009 with a generated key, 100 000 rows in a shuffled order | None out of its place. PostgreSQL does not document it: a conformance test holds it |
| `MERGE … ON false … RETURNING items.n` | Gives the place with no key, but asks for PostgreSQL 17 and takes no `ON CONFLICT` |
| `nextval` in the statement, by a role with `INSERT` alone | `permission denied for sequence` |
| `keep` as `DO UPDATE SET name = tag.name` | Writes a new version of the row, runs the triggers of `UPDATE`, asks for the right to `UPDATE`; refused for an identity or generated column |
| `keep` as one statement with `UNION ALL` | Gives no row when another transaction commits the same key meanwhile |
| `keep` as FR-018 | The row stays where it was (`ctid`, `xmin`); the race gives the row; a role without `UPDATE` may run it |

`ON CONFLICT … DO SELECT` of PostgreSQL 19 does what `keep` does, in one statement. The SQL is written at build time,
without knowing the server: it may be taken once a project can say the oldest version that it runs on.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM578 | An insert from a list is ordered by its item alone |
| ORM579 | `order by` after an insert that is not from a list, or has no `returning` |
| ORM580 | `order by` the item, into an entity without a primary key |
| ORM581 | `keep` without `returning` |
| ORM582 | A list with `keep`, or with `update` and `order by` the item, over a target that has an optional member or is a partial index |

## What has to be proved

On both databases: a list of some thousands of items in no order, with a key that is given, of a default, generated
and composite; `returning` without the key; each action of a conflict; inside a `with` and an `atomic`; under a
policy; a failure in the middle that leaves nothing. On PostgreSQL: the race of `keep`, with the other transaction
held open; `ctid` before and after; a trigger that replaces the key. Each of these fails with the ordering, or the
second statement, taken out.

The XML documentation of the method says which order its rows have, and with `ignore` that some may lack.

## Out of scope

`order by` a member, a condition on the action of a conflict (the newest row wins), whether the row was made,
`returning` of a list in the batch of its parent.
