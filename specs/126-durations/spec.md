# Feature 126: an instant takes `seconds(n)`, `minutes(n)` and `hours(n)`

A lease could not be extended by fifteen minutes where its end is in the row, nor be compared with a moment before the clock of the
database: `l.until + 15` was `ORM065`. The way around it was a transaction and two round trips for one sum (#425).

```goql
mutation extend(id: Uuid, by: Int) {
  update Lease l where l.id == id set { l.until = l.until + minutes(by) }
}

query expired() { from l in Lease where l.until < now() - seconds(30) select l }
```

It is the sister of [117](../117-days-of-a-date/spec.md), the days of a `Date`, and does as it does wherever the two meet.

## The rule

- **FR-001**: `instant + duration` and `instant - duration` give an instant of the same type, for a `DateTime` and a `LocalDateTime`. The
  instant is on the left.
- **FR-002**: A duration is `seconds(n)`, `minutes(n)` or `hours(n)`, which have one length each. `n` is an `Int` or a `Short`, and may be
  negative. A number literal there is an `Int`.
- **FR-003**: A duration is no value: no member, parameter, `let` or result is of its type. It stands beside `+` and `-` and nowhere else.
- **FR-004**: The result is missing where the instant or `n` is, and its type has `?` when one of them has.
- **FR-005**: `l.until += minutes(n)` and `-=` are `l.until = l.until + minutes(n)` and `-`.
- **FR-006**: A function of the module named `seconds`, `minutes` or `hours` wins over that of the language, which is then `std.minutes(n)`
  (105). In an index of a migration too, so that a file from before keeps what it means. Which of the two a call is, is told at the
  statement that has it: a function that a later migration declares changes no index and no kept column that is there.
- **FR-007**: An hour of a `LocalDateTime` is one of the clock on the wall, which skips none.
- **FR-015**: A name is a function or a member, and never both (105, 106), so `seconds`, `minutes` and `hours` are no computed members of an
  `Int`, a `Short` or a scalar of one: `extension Int { hours { this / 60 } }` is `ORM371`. **This is a break**: such a member was taken
  before. The way around is another name, as `in_hours`. A member of a row (`extension Task { hours { … } }`) is not of a number, and stays.

## The ends of the calendar

As for a `Date` (117, FR-006 and FR-007), with the last and the first instant of C#, `DateTime.MaxValue` and `MinValue`.

- **FR-008**: They stay what they are with any duration. PostgreSQL holds them as `infinity` and `-infinity`.
- **FR-009**: Past them, PostgreSQL goes on, and C# fails to read what it has no value for. SQLite fails the statement, in a `where` too, also
  where the result of another instant would be the last or the first one. **Neither gives a null.** An instant out of PostgreSQL's own
  range fails the statement there (`22008`).

## The SQL

```sql
-- PostgreSQL
l.until + make_interval(mins => $2)
now() - make_interval(secs => $1)
-- SQLite
goodb_add_seconds(l.until, 60 * (@p2))
goodb_add_seconds(strftime(…), - (@p1))
```

- **FR-010**: `make_interval` takes the seconds as a `double precision`, and makes microseconds of them. An `Int` of seconds is below 2^53
  microseconds, so nothing is rounded: `make_interval(secs => 2147483647)` is exactly that, and so is the lowest `Int`.
- **FR-011**: SQLite keeps an instant as a text with six digits after the second, and `strftime` keeps three. `goodb_add_seconds` is a
  deterministic function of the provider that adds whole seconds to the ticks, so the six digits stay, and the text has the one width by
  which the order and the equality of texts are those of instants. That is why there is no `milliseconds(n)`.

## What never changes, to PostgreSQL

`pg_operator` and `pg_proc` of PostgreSQL 14 and 17 say the same:

| | |
| --- | --- |
| `make_interval(…)`, `timestamp + interval`, `timestamp - interval` | IMMUTABLE |
| `timezone(text, timestamptz)`, `timezone(text, timestamp)`, which are `AT TIME ZONE` | IMMUTABLE |
| `timestamptz + interval`, `timestamptz - interval` | **STABLE**, since an interval may have days and months |

On a real server a `CHECK` takes a STABLE expression, and an index, its `WHERE` and a generated column refuse it.

- **FR-012**: In a computed member, one that is `@stored` (116) among them, and in a `check`, the sum of a `DateTime` is made on the clock of UTC, which gives the same instant and is
  IMMUTABLE: `((until AT TIME ZONE 'UTC') + make_interval(mins => 30)) AT TIME ZONE 'UTC'`. So an index over a computed member holds it, and
  a query that reads the member has the same expression, which the index serves. Anywhere else the SQL is the short one.
- **FR-013**: The `where:` of an index and a policy take no call, a duration included (`ORM374`), as before.

## Where it is read

Everywhere that arithmetic is: `where`, `select`, a `let`, `order by`, `group`, an aggregate, `set` with `=`, `+=` and `-=`, `insert`, a
computed member, an index over one, a `check`, the body of a function of the schema, and a view.

- **FR-014**: An index over `until` serves `l.until < now() - seconds(30)`, and not `l.until + seconds(30) < now()`, on both databases. The
  build does not turn one into the other: the guide says which to write.

## What is refused

`ORM065`, or `ORM132` in a `check`, once, with what to write. No new code.

| Written | What the message says |
| --- | --- |
| `minutes(5)` alone, in a member, an argument, a `let`, a `select` | It is added to an instant, or taken from one |
| `minutes(5) + l.until` | Write the instant first |
| `minutes(5) + seconds(3)`, `l.until + (minutes(5) + seconds(3))` | Add each of them to the instant |
| `day + hours(1)` | A `Date` takes days: `day + 1` |
| `time + hours(1)` | A `Time` has no day to go on to: compute it in C# |
| `l.until + days(1)` | A day of an instant has 23 or 25 hours where the clocks change: `datetime(day + 1, "00:00", zone)` |
| `hours(l.many)` of a `Long`, a `Byte` or a number with a fraction | It takes an `Int` or a `Short` |
| `l.until + 15` | As in 117, and the duration to write |

`last - first` of two instants stays refused. There are no months, no weeks and no `milliseconds`.
