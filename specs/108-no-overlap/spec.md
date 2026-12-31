# Feature 108: periods that do not overlap, of PostgreSQL

Two bookings of one room may not hold it at the same time. A `unique` refuses equal times only. Asked in #293.

```goql
postgres::extension btree_gist

entity Booking {
  id: Uuid @primary
  room: Room
  starts: DateTime
  ends: DateTime
  cancelled_at: DateTime?

  rules {
    check(starts < ends)
    postgres::no_overlap(starts, ends, per: room, where: cancelled_at is null)
  }
}
```

```sql
ALTER TABLE "booking" ADD CONSTRAINT "booking_check" CHECK ("starts" < "ends");
ALTER TABLE "booking" ADD CONSTRAINT "booking_room_id_starts_ends_excl"
  EXCLUDE USING gist ("room_id" WITH =, tstzrange("starts", "ends") WITH &&) WHERE ("cancelled_at" IS NULL);
```

The first is of the `check`, and the second of the rule. Without `where:` there is no `WHERE`. The end is exclusive: one begins
when the other ends.

## Decided

1. **The user writes `check(starts < ends)`, and the build fails where it is missing** (FR-007). A period of no length overlaps
   nothing, so without the check two rows from the 20th to the 20th both pass, and nobody is told. The rule creates nothing by
   itself but its `EXCLUDE`: what the table refuses is then read in the schema.
2. **The end of a `Date` is exclusive too**, one rule for all types. It is what a hotel writes: who leaves on the 12th frees
   the 12th. Data that keeps the last day in it (leave, rentals by day) is judged wrongly: 10 to 12 and 12 to 14 both pass.
   The check refuses its first period of one day, and so shows the mistake. The guide says to store the day after the last
   one.
3. **`@checked_at(commit)` is left out**, as `unique` has none (097). With it, an `else discard` without `matched by` fails
   on that table always, also where nothing overlaps (`55000`), and that is how one books a room if it is free. What it
   costs: an exchange of two periods needs a third step (FR-024).
4. **A project of both databases is refused**, and not only one of SQLite alone. Other `postgres::` rules do nothing on SQLite
   there, and so tests on SQLite would pass with rooms booked twice.
5. **The language does nothing about a deadlock.** Two inserts that race for one period may end in one. A lock taken before is
   the choice of who writes the program, and the guide shows it (FR-023). The rule stays needed: it holds where somebody
   forgets the lock.

## The rule

- **FR-001**: `postgres::no_overlap(<start>, <end>, per: …, where: …, name: …)` stands in `rules` of an entity, an abstract
  entity or a trait, any number of times. `per:`, `where:` and `name:` may be left out. It is no annotation of a member.
- **FR-002**: The start and the end are two members of one type: `DateTime` (`tstzrange`), `LocalDateTime` (`tsrange`) or
  `Date` (`daterange`), or a `scalar` over it. PostgreSQL has no range of a `Time`.
- **FR-003**: `per:` takes a member, or several in parentheses, `per: (hall, seat)`, as `include:` does. A reference stands for
  all its columns, and a column that two members bring is there once. A collection and a `Json` are refused.
  Without `per:`, no two periods of the table overlap, and no extension is needed.
- **FR-004**: The end may be optional: a missing end is **no end**, and the row holds from its start on. A start may be
  optional only where `where:` asks for it, alone or joined by `&&`: `where: starts is not null`. PostgreSQL reads a missing
  start as "since ever", so a draft without dates would hold the room for all time. The `check` of FR-007 passes where
  either is missing, as every check does, so it is written the same.
- **FR-005**: A row whose `per:` is missing overlaps with none, as nulls differ in a `unique`. There is no `nulls: same`.
- **FR-006**: `where:` is that of `unique`, `language: "sql"` included. The rule is about those rows alone. The `check` is
  about all of them: a cancelled booking too has its start before its end.
- **FR-007**: The rules of the entity have to have `check(<start> < <end>)`, over the same two members, or it is an error at
  the rule, with the line to write. What counts:

  | Written | Counts |
  | --- | --- |
  | `check(starts < ends)`, `check(ends > starts)`, with a `name:` or none, as `postgres::check` too | yes |
  | The same as one side of `&&`: `check(starts < ends && seats > 0)` | yes: a row that fails it fails the whole |
  | One that comes with the entity, by a trait or an abstract entity | yes |
  | `check(starts <= ends)` | no: a period of no length passes |
  | One side of `\|\|`: `check(cancelled_at is not null \|\| starts < ends)` | no: the build does not prove that it covers the rows of the rule |
  | A check in SQL (`language: "sql"`) | no: the build does not read it |

  It is judged on each entity that has a table, with all that it inherits. A rule in a trait whose entities have the check is
  right. The error is `ORM036`, that of a rule which cannot stand as it is written, and its message says why:

  ```text
  'postgres::no_overlap(starts, ends, …)' of 'Booking' needs a check that a period has a length: two of no length never overlap,
  so both would be taken; write 'check(starts < ends)' in 'rules'
  ```

- **FR-008**: The name is `{table}_{per}_{start}_{end}_excl`, of columns, cut as other names are, or that of `name:`. A name
  that is taken is `ORM032`. The check has the name of any other check. The columns of `per:` come first in the index: with
  the range first, a filter by the room alone read 3,299 pages and not 1,301.

## What was seen

PostgreSQL 17.12 and 16.14, with the same results. Room 1 is held from 10:00 to 12:00.

| Case | Result |
| --- | --- |
| 12:00 to 13:00 in room 1; 11:00 to 11:30 in room 2 | Taken |
| 11:00 to 11:30 in room 1 | `23P01`, with the name of the constraint |
| `Date`: 10 to 12, then 12 to 14 | Taken. With the last day in (`'[]'`), refused |
| `Date`: 20 to 20, twice, without the check | **Both taken.** With the check, `23514` |
| The end before the start, without the check | `22000`, which names no constraint and no table. With it, `23514` |
| From 13:00 with no end, then a period in 2030; or start and end missing, then any period | `23P01` |
| Cancelled, and another in its place; then the first is taken back | Taken; then `23P01` |
| Two rows with no room; two of a two-column reference with one part missing | Taken |
| `per:` over `uuid`, `text`, `bool`, `bytea`, numbers, dates, times; `jsonb` or an array; `citext` | Works; `42704`; `42809` |
| One `update` that moves two adjacent bookings an hour later | **`23P01`**: each row is checked as it is written |
| Two rows exchanged by two updates in a transaction | `23P01` at the first. Deferred, taken |
| `btree_gist` missing, with `per:`; without `per:` | `42704`, which does not name the extension; works |

PostgreSQL 18 has `UNIQUE (room_id, period WITHOUT OVERLAPS)`, over one column of a range type and not over two members.

## Writing rows

- **FR-020**: A refused row is the exception of the driver, as for a `unique`: `PostgresException` with `SqlState` `23P01`
  (`PostgresErrorCodes.ExclusionViolation`) and `ConstraintName`. A row that the check refuses is `23514`, as with any check.
- **FR-021**: `else discard` without `matched by` covers the rule: the row is left out, the result is `null`, and of a list
  the first of two that overlap stays. It does not say which rule met, and does not cover the check of FR-007.
- **FR-022**: The rule is no key. `matched by` cannot name it, so `else keep` and `else update` never answer for it:
  PostgreSQL has no `DO UPDATE` for it (`42809`). An upsert by another key that overlaps fails with `23P01`.
- **FR-023**: The guide says that **two plain inserts that race for one free period may end in a deadlock**: `40P01`, after
  one second, in place of `23P01`. One row stays in every case. It shows two ways to have none. The first is `else discard`,
  where a period that is taken is no error. The second is the lock of the parent row, in the same transaction and before the
  insert:

  ```goql
  query lock_room(id: Uuid) {
    from r in Room
    where r.id == id
    for update
    select r
  }
  ```

  Those who book one room then wait for each other, and those of other rooms do not. On PostgreSQL 17, 8 sessions asked for the
  same 150 periods of one room:

  | Written as | Rows | Deadlocks (`40P01`) | Refused (`23P01`) |
  | --- | --- | --- | --- |
  | Plain inserts | 150 | 11 | 1,039 |
  | The lock of the room, then the insert | 150 | 0 | 1,050 |
  | `else discard` | 150 | 0 | 0 |

- **FR-024**: The guide shows how to exchange two periods: in one transaction, move the first to a time far away, then the
  second, then the first. To move many later at once, all go far away and come back.

## Reading: is this room free?

- **FR-030**: `where b.room == room && b.starts < ends && b.ends > starts` **does not use the period in the index**, and
  the guide says so. The index finds the room, and every booking of the room is read. To use the period, the SQL has to
  write the same range with `&&`: a form of its own, for a later feature. No SQL of a unit changes here.

On 17.12, with 200,000 rows, 100 rooms and 2,000 bookings in each (the first two under a generic plan):

| Condition | Rows read | Pages | Time |
| --- | --- | --- | --- |
| The comparison, with the room | 2,000 | 1,301 | 1.17 ms |
| `tstzrange(starts, ends) && tstzrange($2, $3)`, with the room | 2 | 5 | 0.03 ms |
| The comparison, all rooms | 200,000 | 1,274 | 7.2 ms |
| The range, all rooms | 200 | 78 | 0.46 ms |

## Migrations and the database

- **FR-040**: `add`, `adopt` and `remove postgres::no_overlap(name: "…")` stand in `alter entity`, and the rule in `rules`
  of `create entity`. They are of the rule alone: the check is added and removed as any other. Where both are new, `create`
  writes the check first, and it is a statement of its own: together, PostgreSQL answers a wrong row with `22000`. At the
  end of a file a rule has its check, as in a schema, or it is the error of FR-007.
- **FR-041**: Where rows overlap already, `apply` fails with `ORM244` and the query that lists the pairs, and leaves nothing.
  `create` warns of it. PostgreSQL takes no `NOT VALID` here. The guide says that `add` locks the table for reads and
  writes while it makes the index: 3.5 s for 200,000 rows, where a `unique` took 0.06 s.
- **FR-042**: A rename of a member, a reference or the entity keeps the rule, and derived names follow. A change of the type of
  the start or the end removes the rule before and adds it after.
- **FR-043**: Before a member of the rule is dropped or kept, `create` writes the `remove`. PostgreSQL refuses to drop a column
  of the period or of `where:` (`2BP01`), and drops the rule **without a word** with a column of `per:`.
- **FR-044**: `status`, `apply` and `baseline` look for it by its name and compare its parts in any order, its `where:`, and
  that it is not `DEFERRABLE`, over the temporary copy of 101. One that lacks or differs is `ORM645`, with the SQL that
  makes it. The bounds `'[)'` written out are the same rule. What could not be compared is a warning.
- **FR-045**: `adopt` takes a rule that a `sql` block made, by the same comparison, and refuses another one with both
  definitions. A constraint over a generated column of a range is another one, and stays in its `sql` block. It judges the rule
  alone. Where the database lacks the check that the schema has to have, `create` writes `add check(starts < ends)` beside the
  `adopt`, as for every check that the migrations do not know.
- **FR-046**: The user declares `btree_gist`, as every extension (043), in any schema. `EnsureCreatedAsync` makes the rule with
  the table, and adds it to no table that exists.

## Errors, at build time

| Says | How to correct it |
| --- | --- |
| The entity has no `check` that the start is before the end (`ORM036`, FR-007) | The line `check(starts < ends)` |
| The project runs on SQLite, alone or too, which cannot refuse periods that overlap | `GoodbDatabases` of `PostgreSql` alone, or no rule |
| `per:` needs `btree_gist`, and no file declares it | The line `postgres::extension btree_gist` |
| The start and the end are not two members of one of the three types | The types, and what these two are |
| The start may be missing | Make it required, or `where: starts is not null` |
| A member of `per:` that has no equality in the index, is there twice, or is the start or the end | Which one, and why |
| `no_overlap` without `postgres::`, or with `sqlite::` | `postgres::no_overlap(…)` |

## What proves it

- **SC-001**: On PostgreSQL, each case of the table above that a schema can say gives its result through units, for the three
  types. Those without the check, with `'[]'` and deferred are none.
- **SC-002**: Of sessions that race with `else discard` for one period, one gets the row, the others `null`, and none fails.
  Of those that lock the parent first, one gets the row, the others `23P01`, and none `40P01`.
- **SC-003**: `create`, `apply`, `status` find nothing to do after each of: add, rename, change of type, drop of each member.
- **SC-004**: `adopt` takes the constraint of the issue, with the check added beside it or there before, also with its parts
  exchanged or `'[)'` written, and refuses one with `'[]'`, another `where:`, `DEFERRABLE`, or a generated column.
- **SC-005**: Each error of the table has a test of its place and its text. Each line of the table of FR-007 has one that
  builds or does not.

## Out of scope

A form that asks whether two periods overlap; `nulls: same`; ranges of numbers; one part of a reference in `per:`; a word for
"the last day is in"; `@checked_at(commit)`; the rule on PostgreSQL alone in a project of both databases; and anything of the
language against a deadlock.
