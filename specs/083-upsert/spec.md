# Feature Specification: `upsert`

**Feature Branch**: `083-upsert`

**Created**: 2026-12-28

**Status**: Draft, waits for the approval of its syntax

**Amends**: [023](../023-upsert/spec.md) (`on conflict … update` is replaced), [055](../055-records/spec.md) (FR-017,
FR-018), [063](../063-indexes/spec.md) (naming a partial index), [080](../080-insert-results/spec.md) (`order by row`)

## Context

"Write this row by its key" is written today as an `insert` that meets a conflict: the clause of SQL, with its mechanism
in front and its purpose behind. It has three faults.

- **The members are written twice**, once to insert and once to update, also where both say the same.
- **One name is two rows.** `p` is the new row in the `insert`, and the stored one in the `update`.
- **It looks from one side alone.** There are two ways to come to it, and only the first reads well:

| Coming from | Is sure of | Has to say besides |
| --- | --- | --- |
| **An insert that may meet a row** | what a new row is | what changes in the row that is there |
| **An update that may meet none** | what changes | what a new row needs more |

Both are the same statement of the database. `upsert` says what is common once, and lets either side say its own.

```goql
# Both rows get the same.
mutation save_reading(id: Uuid, seen_at: DateTime, value: Decimal) {
  upsert Reading r by r.id {
    r.id = id
    r.seen_at = seen_at
    r.value = value
  }
}

# An insert that may meet a row: the stock is added to, and not replaced.
mutation receive_product(id: Int, name: String, quantity: Int) {
  upsert Product p by p.id {
    p.id = id
    p.name = name
  } new {
    p.units_in_stock = quantity
  } existing {
    p.units_in_stock += quantity
  }
}

# An update that may meet none: the visit counts, and the first one also makes the page.
mutation visit(id: Uuid, path: String, at: DateTime) {
  upsert Page p by p.path {
    p.path = path
    p.last_visit = at
  } new {
    p.id = id
    p.first_visit = at
    p.visits = 1
  } existing {
    p.visits += 1
  }
  returning p.visits
}

# Only what is newer, for a whole list.
mutation save_readings(readings: List<NewReading>) {
  upsert Reading r from row in readings by r.id {
    r.id = row.id
    r.seen_at = row.seen_at
    r.value = row.value
  } when existing.seen_at <= row.seen_at
}
```

## The form

```text
upsert Entity alias [from item in list] [by member, …] { common }
  [new { … }] [existing { … }] [when condition]
  [returning …]
```

- **FR-001**: The first block is what both rows get. `new` is what only a row that is made gets, and `existing` what only
  a row that was there gets. Each may be left out, and the first block too may hold no more than the key.
- **FR-002**: A new row is the first block and `new`; a row that exists is changed by the first block and `existing`.
- **FR-003**: A member is assigned in one block, or in `new` and in `existing`. In the first block and in one of the
  others it is an error (`ORM590`): the reader would have to know which one wins.
- **FR-004**: `new` comes before `existing`. `upsert`, `by`, `new`, `existing` and `when` are words only where this form
  has them: a parameter, a member or an alias may have these names, save an alias or a parameter `existing` that is read
  inside of an `upsert` (`ORM591`).

### `by`: which row

- **FR-005**: The members of `by` are the primary key, one `@unique` of the entity, or those of a partial unique index,
  in any order, by the rules of 023, 040 and 063 (`ORM090`, `ORM511`, `ORM512`, `ORM514`; the condition of an index
  stands after them, `by t.venue, t.name where t.deleted_at == null`).
- **FR-006**: Without `by` it is the primary key.
- **FR-007**: Each of them gets its value in the first block, or by a default that the row has without it
  (`session::x`). In `new` or `existing` it is `ORM091`: it is what the two rows have in common.
- **FR-008**: The primary key, where it is not in `by`, is assigned in `new` alone (`ORM592`). A row that exists keeps
  its key, and the error says where to put it.
- **FR-009**: Finding the row by anything else, as a name that is not unique, is no `upsert`: more than one row may be
  there. That stays an `update` and an `insert` in one `atomic`.

### What a new row needs

- **FR-010**: Every required member without a default is in the first block or in `new`, by the rules of an `insert`,
  **also when the row nearly always exists**. Both databases look at the new row before they look for the one that is
  there, and refuse a missing value (measured below). An update whose caller cannot say what a new row would be is an
  `update`.
- **FR-011**: Defaults, generated keys, `overwrite` and positions of a list act in a new row as in an `insert`.
  `overwrite` stands in `new` alone.

### What happens to a row that exists

- **FR-012**: It gets nothing but what the first block and `existing` say. A default does not touch it. A counted
  `@concurrency` member gets 1 more, as today; one that the application counts is refused as today.
- **FR-013**: `existing.member` is the stored value, and is read in `existing` and in `when`. The alias stands only on
  the left of an assignment: on the right it would not say which of the two rows it is (`ORM593`, which says to write
  `existing.member`). `+=`, `-=` and `??=` act on the stored value, and stand in `existing` alone.
- **FR-014**: When nothing but the key is left to change, there is nothing to update, and it is `ORM059`, which names
  `ignore` and `keep`.

### `when`: only if

- **FR-015**: `when` is a condition on **changing the row that exists**. A row that does not exist is always made. So the
  condition reads `existing` somewhere (`ORM594`): one that did not would look like a condition on the whole command.
- **FR-016**: It takes members of `existing`, parameters, members of the item, `session::x` and literals, with the
  operators of a `where`. No other entity, no subquery and no aggregate (`ORM093`).
- **FR-017**: Where it does not hold, the row stays as it is: no value, no version, no trigger of `UPDATE`. A comparison
  with a value that is missing does not hold, as in a `where`; "or none yet" is
  `when existing.seen_at == null || existing.seen_at <= seen_at`.

## What the method gives

| | Without `when` | With `when` |
| --- | --- | --- |
| One row | What a plain `insert` gives, never `null` | The same, `null` where the row stayed |
| A list, no `returning` | The number of rows made or changed | The same; the rows that stayed do not count |
| A list, `returning` | A row for each item | The rows made or changed |

- **FR-018**: `returning` reads the row as stored. With `when`, `returning r.a` of an optional member is refused
  (`ORM093`): `null` would not say which it was.
- **FR-019**: In a `with`, an `upsert` without `when` is bound as an `insert` is. With `when` it is `ORM092`, since there
  may be no value.
- **FR-020**: `order by row` (080) holds. The rows are found by the members of `by`, and those that stayed are left out.
- **FR-021**: The result does not say whether the row was made or changed (out of scope, below).
- **FR-022**: When an `insert` comes to give the number of rows ([081](../081-explicit-streams/spec.md) and what goes with
  it), an `upsert` does too.

## What runs

```sql
INSERT INTO reading AS r (id, seen_at, value)
SELECT … FROM unnest($1, $2, $3) AS i(c0, c1, c2)
ON CONFLICT (id) DO UPDATE SET seen_at = excluded.seen_at, value = excluded.value
WHERE r.seen_at <= excluded.seen_at
```

- **FR-023**: One statement and one round trip on both databases, from whichever side one comes. It is never an `update`
  followed by an `insert`: between the two another session can make the row.
- **FR-024**: An `upsert` that says what an `on conflict … update` said gives the SQL that it gave, byte for byte.
- **FR-025**: In a list, the item is read through what the new row would have (`excluded`), so an item that `existing` or
  `when` reads is assigned as it is to a member of the new row (`ORM445`), as today.
- **FR-026**: One key twice in a list is refused and nothing is written, also with `when`, and on both databases.
  PostgreSQL alone would refuse it or not by the values that are stored (measured below), so with `when` the statement
  counts the items of each key itself, as it does on SQLite.
- **FR-027**: Policies, keys of another owner (054, 055), collections and column types hold as in the two commands it is
  made of. The role needs the right to insert **and** to update, also when the row exists.
- **FR-028**: PostgreSQL locks a row that `when` leaves, until the transaction ends. The guide says it.

## Measured, and why not otherwise

PostgreSQL 17 and SQLite 3.51.

| Tried | Seen |
| --- | --- |
| An older, a newer, an absent stored value and a new row, in one list with a condition | The newer and the new one are written and returned; the other two stay |
| A row that exists, and a new row without a required member | Refused by both, though the row would only be updated: hence FR-010 |
| A row that exists, in PostgreSQL, with triggers | Those of `INSERT` (`BEFORE`) run too, and then those of `UPDATE` |
| A role with `UPDATE` and without `INSERT` | `permission denied`, though the row exists |
| One new key twice, the second refused by the condition | PostgreSQL fails; SQLite writes the first and says nothing |
| One stored key twice, both refused by the condition | PostgreSQL does **not** fail |
| One stored key twice, the first accepted | PostgreSQL fails |
| A row that the condition leaves | It is locked (`xmax`) and unchanged |

Forms that were weighed:

- **`insert … on conflict (…) update { … } where …`**: the clause of SQL; the three faults above stay.
- **`update … else insert { … }`**: reads well from the second side alone, and its `where` could find many rows or none
  for a reason that is not the key.
- **`existing` that replaces the first block**, instead of adding to it: every common member would be written twice again.
- **A block that wins over another** for one member: short, but one has to know the order (FR-003).

## What it replaces

- **FR-029**: `on conflict (…) update { … }` is removed (`ORM105`, which shows the `upsert`). `on conflict … ignore` and
  `keep` stay as they are until their own form is decided.
- **FR-030**: `tooling/convert-annotations` rewrites it, with the same meaning: what both blocks assign alike and the key
  go to the first block, the rest of the insert to `new`, the rest of the update to `existing`, and a stored member that
  is read gets `existing.` in front. The files that it gives produce the same SQL (FR-024), which is its test.
- Migrations: an `insert` of a `.goml` takes no conflict clause today, and gets no `upsert` here.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM590 | A member in the first block and in `new` or `existing` |
| ORM591 | A name `existing` that hides the stored row |
| ORM592 | The primary key, not in `by`, outside of `new` |
| ORM593 | The alias read where two rows are meant |
| ORM594 | A `when` that does not read `existing` |

`ORM059`, `ORM090`–`093`, `ORM105`, `ORM160`, `ORM445` and `ORM511`–`514` get the words of the new form.

## To prove

On PostgreSQL and SQLite, each from both sides: the row exists, and it does not. One row and a list; the primary key, a
`@unique`, a reference in it, and a partial index; a condition that holds, does not, and meets a missing value; two sessions
over one key, stored and new; one key twice in a list, in the cases measured above; a policy that hides the row that exists;
a `@generated` key; a counted version; `with`, `atomic`, `returning`, `order by row`; one round trip. The files of the
repository, converted, give the SQL they gave.

## Out of scope

Telling a row that was made from one that was changed; the row as it was before; an `upsert` by members that are no key;
`upsert` in a migration; the form of `ignore`, `keep` and `for update`.
