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
- **FR-004**: A zone is a name of IANA, on both databases, and no file under `posix/` or `right/`. A constant that is not
  one, written after `in zone` or in the `let` that is named there, is `ORM677`, judged against a list that goes with the
  generator. Where the zone is a parameter or a value of the session, also through a `let`, a text
  that has not the shape of a name, as an offset, a text of POSIX or an abbreviation, throws `TimeZoneNotFoundException`
  before anything is sent, unless the filter that holds it is off. Anywhere else, as in a column, an expression or a
  `with` binding, such a text is refused no later than by the statement that uses it. So is a name of the right shape
  that the database does not know.
- **FR-005**: `zone` is a word of the language only after `in` and before a value. `x in zone` is still a list parameter
  of that name.
- **FR-006**: A `where` that compares the `date` of a stored instant with a day that is the same for every row also bounds
  the instant in UTC, so that its index is used (#281). The condition stays, and the rows are the same.

## Decisions

- `in zone` binds as tightly as a member or a call: `s.sold_at in zone tz == at` compares two `LocalDateTime`. A member
  is read of it in parentheses, `(s.sold_at in zone tz).date`, or through a `let`.
- A member of an entity wins over a member of a value: the new names are looked for only after the path to a value, so a
  column named `date` is read as before.
- A `check`, a policy and an index take neither the members nor `in zone`.
- The names that are also abbreviations (`EST`, `CET`, …) are not in the list. PostgreSQL reads them as abbreviations, of
  one offset for the whole year, and `TimeZoneInfo` as zones with daylight saving time.
- PostgreSQL reads a text that names no zone it knows as a zone of POSIX, which always has an offset, and reads its sign
  the other way round. So the shape of a name is: an area and names without digits, `Etc/GMT` with an offset, or one of
  the names without `/`. It is one regular expression, read by .NET and by PostgreSQL, and a test holds it to the list.
  It refuses `posix/` and `right/`, which a server with the rules of its system has, and whose `right/` counts leap
  seconds.
- A column is guarded in the SQL, with `CASE`: a text of another shape becomes one that PostgreSQL refuses, a zone of
  POSIX that opens `<` and does not close it. SQL raises no error in an expression, and a guard that reads
  `pg_timezone_names` would read it for each row.
- A value is not judged against the list: a server may have newer rules than the generator.
- On PostgreSQL the rules of the zones are those of the server; on SQLite, those of the machine that runs the
  application.

- With the bounds, the index may leave no row to read the zone for, so a zone that is the same for every row is asked for once,
  in the same condition: a `delete` with an unknown zone fails and does not write nothing. This holds where the table that
  the statement reads is empty. It does not where the condition is inside an `EXISTS` over its row, as that of a `delete`
  by a member of a reference: with no row, nothing is asked for and nothing is written. A wrong zone in a column is
  refused only where its row is within the bounds.
- There are no bounds where the zone can neither be asked for once nor is a column of a stored row: one of a function of
  the database, of a query, of an aggregate, of a value computed from a column, or of a value that a query around
  computes, which the SQL reads as a column too. A column of a query around has none either where that query's rows
  are those of a step or of a page of it, which is read as no table: the rows are the same, and the index is not used.
- The bounds of FR-006 are a day wider than the day on each side, since no zone is a day from UTC, and do not depend on the
  zone. They never replace the condition: from one midnight to the next is wrong where the clocks go back over midnight, as in
  Havana. The upper one is taken in (`<=`): PostgreSQL holds the last `Date` and the last instant as `infinity`, and
  nothing is before it. SQLite counts no day after `9999-12-31`, so the last instant stands for it.

## Where the databases differ

- Another case of a name, as `america/sao_paulo`, that arrives in a value is taken by one database or machine and refused
  by another.
- Before standard time, an offset had seconds: PostgreSQL counts them and `TimeZoneInfo` leaves them out.
- `DateTime.MinValue` and `MaxValue` are `-infinity` and `infinity` on PostgreSQL, which have a `date` and no `time`,
  `year`, `month`, `day` or `hour`.

## Not here

From a `LocalDateTime` back to an instant (an hour may happen twice or never), weeks, and arithmetic with dates.
