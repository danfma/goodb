# Feature 117: a `Date` takes days

The day after a `Date` could not be written: `datetime(day + 1, "00:00", tz)` was `ORM065`, and a period `[day, next day)` took two
parameters from the application (#411).

```goql
query of_day(day: Date, tz: String) {
  from b in Booking
  where b.starts >= datetime(day, "00:00", tz) && b.starts < datetime(day + 1, "00:00", tz)
  select { b.id; nights = b.last_day - b.first_day }
}
```

## The rule

| Written | Gives | |
| --- | --- | --- |
| `day + n`, `day - n` | `Date` | `n` is an `Int` or a `Short`, and may be negative |
| `last - first` | `Int` | the days between, negative where `last` comes first |

- **FR-001**: A `Date` has nothing smaller than a day, so the number is of days and nothing else. The `Date` is on the left.
- **FR-002**: The result is missing where one side is, and its type has `?` when one of them has.
- **FR-003**: A number literal beside a `Date` is an `Int`, whatever the place around expects. In a difference, a text literal beside a
  `Date` is a date, as in a comparison: `b.last_day - "2026-01-01"`.
- **FR-004**: `a.day += n` and `a.day -= n` are `a.day = a.day + n` and `a.day = a.day - n`, as for a number.
- **FR-005**: No function for it, no months, and no operators declared by users.

## The ends of the calendar

- **FR-006**: `DateOnly.MaxValue` and `MinValue` stay what they are with any number of days. PostgreSQL holds them as `infinity` and
  `-infinity`, which no number moves, and `datetime` does the same with them (109, FR-007). A period without an end has none a day later.
- **FR-007**: **Any other result has to be after the first day of the calendar and before the last, or the statement fails, on both
  databases**: 0001-01-02 to 9999-12-30. So it is in a `where` too, where PostgreSQL alone would go on with the year 10000, and SQLite
  with a null.
- **FR-008**: A difference with the first or the last day fails on both: nothing is between a day and `infinity`.

The last day itself is no result because the two databases would not agree on it: `9999-12-30 + 1` is a finite date on PostgreSQL,
which C# reads as `DateOnly.MaxValue` and which no comparison with `DateOnly.MaxValue` finds.

## What came of each case

PostgreSQL 17.12, and `date()` and `julianday()` of SQLite 3.45.

| Case | PostgreSQL | SQLite by itself | Goodb, on both |
| --- | --- | --- | --- |
| `2028-02-28 + 1`, a leap year; `2027-02-28 + 1` | 2028-02-29; 2027-03-01 | the same | the same |
| `2026-01-01 + (-1)`, `2026-01-01 - (-1)` | 2025-12-31, 2026-01-02 | the same | the same |
| `2026-01-01 + 2147483647`, `- (-2147483648)` | error `22008` | **null** | error |
| `MaxValue + 1`, `MaxValue - 1` | `infinity` | **null**; 9999-12-30 | `MaxValue` |
| `MinValue + 1`, `MinValue - 1` | `-infinity` | 0001-01-02; **0000-12-31** | `MinValue` |
| `9999-12-30 + 1` | 9999-12-31, which is not `infinity` | 9999-12-31 | error |
| `9999-12-30 + 2` | **10000-01-01**, which C# cannot read | **null** | error |
| `0001-01-02 - 1` | 0001-01-01, which is not `-infinity` | 0001-01-01 | error |
| `0001-01-02 - 2` | **0001-12-31 BC** | **0000-12-31** | error |
| A null on either side | null | null | null |
| `2026-03-01 - 2026-02-01`, and the other way | 28, −28, an `integer` | 28.0, −28.0 | 28, −28 |
| `MaxValue - day`, `day - MinValue`, `MaxValue - MaxValue` | error `22008` | a number | error |
| `day + smallint`; `day + bigint` | a date; no such operator | a date | a date; `ORM065` |
| `$1 + $2`, `$1::date + $2`, without types | error `42725`, not unique | | each has its type |

## The SQL

```sql
-- PostgreSQL
CAST($1 AS date) + CAST($2 AS integer) + 2142110010 - 2143831437 + 1721427
b.last_day - b.first_day
-- SQLite
goodb_add_days(@p1, @p2)
goodb_days_between(b.last_day, b.first_day)
```

- **FR-009**: The three numbers hold FR-007. PostgreSQL has no way to raise an error in an expression, but it refuses a date of its own
  that is out of its range: 2142110010 is the days from 9999-12-30 to its last date, and 1721427 those from its first one to 0001-01-02.
  They add up to nothing, `infinity` stays what it is, and the operand is written once.
- **FR-010**: SQLite calls two deterministic functions of the provider, as `date()` says null for an error.
- **FR-011**: A side whose type PostgreSQL may not know, as a parameter, is written with it.

## Where it is read

Everywhere that arithmetic is: `where`, `select`, a `let` before and after `from`, `order by`, `group`, `set`, `insert`, `when`, an
argument of `datetime(…)`, a computed member, and the body of a function of the schema.

- **FR-012**: A `check` and an index over a computed member take it too: both databases compute the same, from the values alone. A row
  whose result does not exist (FR-007, FR-008) is then refused, on both.
- **FR-013**: `where s.day >= day + 1` searches the index of `day`, and `where (s.at in zone tz).date == day + 1` that of the instant, by
  the bounds that the build adds (093).

## What is refused

`ORM065` at the operator, once, with what to write. No new code.

| Written | What the message says |
| --- | --- |
| `DateTime + 1`, `LocalDateTime + 1`, `Time + 1` | The number could be of days, hours or seconds; the `.date` to write |
| `DateTime - DateTime`, and of the other two | So could the difference |
| `1 + day` | Write the `Date` first |
| `day + long`, `day + decimal` | The number of days is an `Int` or a `Short` |
| `day + day` | `-` gives the days between |
| `day * 2` | A `Date` takes `+` and `-` alone |

A `Byte` is refused as a `Long` is: the two types of FR-001 are the rule.
