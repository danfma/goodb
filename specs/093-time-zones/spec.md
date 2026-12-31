# Feature 093: The Day of an Instant in a Time Zone

**Feature Branch**: `feat/issue-150`

**Status**: Implemented

## Context

A `DateTime` is an instant, so it has no day until somebody says where. A query could not take its day, and `group by`
([087](../087-aggregates/spec.md)) could not answer "sales of each day".

```goodbql
query sales_by_day(tz: String) {
  from s in Sale
  let local = s.sold_at in zone tz            // DateTime -> LocalDateTime
  group s by day = local.date into g
  order by g.day
  select { g.day; total = sum(from s in g select s.amount) }
}
```

## Requirements

- **FR-001**: `<DateTime> in zone <String>` is the `LocalDateTime` that the clocks of that place show. The zone is a
  literal, a parameter, a member or a value of the session. Where the instant or the zone is missing, so is the result.
- **FR-002**: `LocalDateTime` has the members `date`, `time`, `year`, `month`, `day` and `hour`. `Date` has `year`,
  `month` and `day`. `date` is a `Date`, `time` is a `Time`, and the others are an `Int`. A missing value has missing
  members.
- **FR-003**: A `DateTime` has none of them. `s.sold_at.date` is `ORM678`, which shows `in zone`. No zone is assumed.
- **FR-004**: A zone is a name of IANA. A literal that is not one is `ORM677`, judged against a list that goes with the
  generator. Another unknown name fails when the statement runs, on both databases.
- **FR-005**: `zone` is a word of the language only after `in` and before a value. `x in zone` is still a list parameter
  of that name.
- **FR-006**: A condition over the local day does not use the index of the column. The guide shows how to filter by the
  two instants where the day begins and ends.

## Decisions

- `in zone` binds as tightly as a member or a call: `s.sold_at in zone tz == at` compares two `LocalDateTime`. A member
  is read of it in parentheses, `(s.sold_at in zone tz).date`, or through a `let`.
- A member of an entity wins over a member of a value: the new names are looked for only after the path to a value, so a
  column named `date` is read as before.
- A `check`, a policy and an index take neither the members nor `in zone`.
- The names that are also abbreviations (`EST`, `CET`, …) are not in the list. PostgreSQL reads them as abbreviations, of
  one offset for the whole year, and `TimeZoneInfo` as zones with daylight saving time.
- On PostgreSQL the rules of the zones are those of the server; on SQLite, those of the machine that runs the
  application.

## Where the databases differ

- PostgreSQL also takes another case, an abbreviation or an offset that arrives in a value, and reads the sign of the
  offset the other way round. SQLite refuses all three.
- Before standard time, an offset had seconds: PostgreSQL counts them and `TimeZoneInfo` leaves them out.
- `DateTime.MinValue` and `MaxValue` are `-infinity` and `infinity` on PostgreSQL, which have a `date` and no `time`,
  `year`, `month`, `day` or `hour`.

## Not here

From a `LocalDateTime` back to an instant (an hour may happen twice or never), weeks, and arithmetic with dates.
