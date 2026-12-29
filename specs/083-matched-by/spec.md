# Feature Specification: `matched by … else`

**Feature Branch**: `083-matched-by`

**Created**: 2026-12-28

**Status**: Approved syntax

**Replaces**: the `on conflict` clauses of [023](../023-upsert/spec.md), [055](../055-records/spec.md) (FR-017, FR-018),
[063](../063-indexes/spec.md) and [080](../080-insert-results/spec.md) (`keep`). What they do stays, unless said here.

## Context

A write by a key comes from one of two sides: an `insert` that may meet a row, or an `update` that may meet none. The
clause of SQL knows the first alone, puts its mechanism in front, and repeats the members in its `update`. Here the
command says what is tried, `matched by` how a row is recognised, and `else` what happens otherwise.

```goql
# An insert that may meet a row: the visit is counted, and the first one is remembered.
insert Page p matched by p.path {
  p.id = id
  p.path = path
  p.first_visit = at
  p.last_visit = at
  p.visits = 1
} else update same except p.first_visit {
  p.visits += 1
}

# Only what is newer, for a list; otherwise the row that is there comes back.
insert Reading r from row in readings matched by r.id {
  r.id = row.id
  r.seen_at = row.seen_at
  r.value = row.value
} else update same if r.seen_at <= row.seen_at
  else keep
returning r

# Get it, or make it.
insert Tag t matched by t.name { t.id = id  t.name = name } else keep
returning t

# Make it, unless any unique key is taken.
insert Tag t { t.id = id  t.name = name } else discard

# An update that may meet none.
update Page p matched by p.path == path {
  p.last_visit = at
  p.visits += 1
} else insert same {
  p.id = id
  p.first_visit = at
  p.visits = 1
}
```

## The form

```text
insert Entity alias [from item in list] [matched by member, … [where condition]] { … }
  else keep | else discard
  | else update [same [except member, …]] [if condition] [{ … }] [else keep | else discard]

update Entity alias matched by member == value, … [where condition] { … }
  else insert [same [except member, …]] [{ … }]
```

`returning` and `order by row` follow, as today. The new words are words only in these places.

- **FR-001**: The members of `matched by` are the primary key, one `@unique`, or those of a partial unique index, in any
  order, by the rules of 023, 040 and 063. The `where` picks a partial index, as it does today.
- **FR-002**: `matched by` is written also for the primary key. Only `else discard` goes without it, and then means any
  unique key. `else keep` and `else update` without it, and `matched by` without an `else`, are `ORM590`.
- **FR-003**: In an `insert`, the key gets its values in the block or by a default (`session::x`). In an `update`, they
  stand in `matched by`, compared with `==` alone; the new row gets them from there.
- **FR-004**: Every block is whole. What the first says holds in the second only by `same`.

### `same`

- **FR-005**: `else update same` takes the assignments of the `insert`, save the members of the primary key, those of
  `matched by`, and what is written with `overwrite`. So the key of a row never changes.
- **FR-006**: An assignment of the block that follows wins over the copied one. `except` names what is neither copied nor
  assigned there; a member that would not be copied anyway, or that the block assigns, is `ORM591`.
- **FR-007**: `else update` with neither `same` nor a block is `ORM059`; so is a `same` that leaves nothing.
- **FR-008**: `else insert same` takes the `=` of the `update`. A `+=`, `-=` or `??=`, or a value that reads the stored
  row, has no meaning in a new row: `ORM593`, until the block gives the member a value or `except` names it.
- **FR-009**: The SQL is that of the same assignments written out.

### `else update`

- **FR-010**: In its block and in its `if`, the alias is the row that is stored, as in any `update`; parameters and the
  item of the list are what comes. Assigning a member of the key is `ORM091` (`matched by`) or `ORM592` (primary key).
- **FR-011**: `if` takes members of the row, parameters, members of the item, `session::x` and literals. No other entity,
  no subquery, no aggregate (`ORM093`). It has to read the row (`ORM594`).
- **FR-012**: Where it does not hold, the row stays: no value, no version, no trigger of `UPDATE`. A comparison with a
  missing value does not hold. What the method then gives is said by the last `else`; without one it is `discard`.
- **FR-013**: Defaults do not touch the row. A counted `@concurrency` member gets 1 more.

### `else insert`

- **FR-014**: Every required member without a default has a value for the new row, **also when the row nearly always
  exists**: both databases look at the new row first (measured below).
- **FR-015**: It takes no `if`, no `keep` and no `discard` (`ORM594`): there, `else` means that no row is there. A
  condition is written from the side of the `insert`.
- **FR-016**: `update … matched by` without `else insert`, and over a list, are not part of this (`ORM590`).
  Neither is a parameter, record member or `with` value that may be missing: it meets no row, and each call would
  insert one more. A computed value is not judged.

## What the method gives

| When the row exists | It | One row | A list |
| --- | --- | --- | --- |
| `else keep` | stays | the stored row | the stored row |
| `else discard` | stays | `null` | no row |
| `else update` | changes | the row as changed | the row as changed |
| `else update if …`, refused | stays | by its last `else` | by its last `else` |

- **FR-017**: What may be `null` is refused in a `with` (`ORM092`) and for `returning` of one optional member (`ORM093`).
- **FR-018**: `keep` needs `returning`, or a `with` (`ORM581`), also after `if`. It is the second statement of 080, in the
  same round trip. The rules of 080 for lists hold (`ORM582`).
- **FR-019**: Without `returning` the result is that of today. A row that stayed is not counted.

## What runs

- **FR-020**: Both sides are one `INSERT … ON CONFLICT … DO UPDATE … [WHERE …]`, atomic, in one round trip. Never an
  `update` followed by an `insert`: another session could make the row between them.
- **FR-021**: What says the same as a form of today gives the same SQL, byte for byte.
- **FR-022**: In a list, a member of the item that the update reads is assigned as it is in the insert (`ORM445`).
- **FR-023**: One key twice in a list with `else update` writes nothing and fails, on both databases, with `if` too. As
  PostgreSQL decides that by the stored values (below), the statement with an `if` counts the items of each key itself.
- **FR-024**: Policies, shared parts of keys, collections and column types hold as today. The role needs the rights to
  insert and to update. PostgreSQL locks a row that `if` leaves; the guide says both.

## Measured

PostgreSQL 17 and SQLite 3.51.

| Tried | Seen |
| --- | --- |
| Older, newer, missing stored value and new row, in one list with a condition | The newer and the new one are written |
| A row that exists, new row without a required member | Refused by both |
| A role with `UPDATE` alone, over a row that exists | `permission denied` |
| One new key twice, the second refused by the condition | PostgreSQL fails; SQLite writes the first |
| One stored key twice, both refused by the condition | PostgreSQL does not fail |
| A row that the condition leaves | Unchanged, and locked |

## Weighed

- **The clause of SQL with a `where`**: the members twice, and the mechanism in front.
- **A command `upsert` with blocks for each case**: one more verb, and the reader has to add up blocks.
- **A first block that holds in the second without a word**: a date of creation would be overwritten unseen.
- **Named fragments**: made for reuse in many places; here it is once, a line below.

## What it replaces

- **FR-025**: `on conflict` is removed (`ORM105`, which shows the new form). `tooling/convert-annotations` rewrites
  `ignore` to `else discard`, `keep` to `else keep`, and `update` to `else update`, with `same` where it is shorter and
  means the same. It never writes `same except`, which would update a member that the update did not list. The converted files give the SQL they gave.

| Number | Says |
| --- | --- |
| ORM590 | `matched by` or `else` where the other is missing, or a form that is not there |
| ORM591 | `except` of a member that is not copied |
| ORM592 | The primary key assigned in `else update` |
| ORM593 | A change of a stored value copied to a new row |
| ORM594 | An `if` that does not read the row, or an `else` that has no meaning there |

The diagnostics of 023, 055, 063 and 080 get the words of the new form.

## To prove

On PostgreSQL and SQLite, from both sides, with the row there and not: one row and a list; primary key, `@unique`, a
reference in it, partial index; `same`, `except`, and a block that wins; `if` that holds, does not, and meets a missing
value, with each `else`; two sessions over one key; one key twice in a list; a policy that hides the row; a generated key; a
counted version; `with`, `atomic`, `returning`, `order by row`; round trips counted.

## Out of scope

Telling a row that was made from one that was changed; the row as it was before; `update` from a list; migrations.
