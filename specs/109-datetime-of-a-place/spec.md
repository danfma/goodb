# Feature 109: the instant of a date and a time of a place

`x in zone tz` goes from an instant to what the clocks of a place show. `datetime(day, time, zone)` goes back (#294).

```goql
query still_valid(tenant: Int, day: Date) {
  from p in Pass
  where p.tenant.id == tenant && p.until > datetime(day, "00:00", p.tenant.tz)
  select p
}
```

```sql
-- PostgreSQL
FROM pass p JOIN tenant t ON p.tenant_id = t.id
WHERE p.tenant_id = $1 AND p.until > ((CAST($2 AS date) + TIME '00:00:00') AT TIME ZONE t.tz)
-- SQLite
WHERE p.tenant_id = @p1 AND p.until > goodb_instant(@p2, '00:00:00', t.tz)
```

On PostgreSQL a zone of a column stands inside the guard that `in zone` writes, left out here. The function comes under the
rules of [105](../105-one-syntax/spec.md), after it, and takes the zone of [093](../093-time-zones/spec.md).

## Decided

- **The result follows the database.** Of a midnight or of an hour that happens twice, `datetime` gives the second, as
  PostgreSQL does (FR-005). So where the clocks go back over midnight, the first hour of that day is before
  `datetime(day, "00:00", tz)`. From 2000 to 2026 it is 133 of 4.4 million days, in 15 zones: the Azores each October,
  Havana until 2025. The guide says so. There is no second function for the start of a day: it would be SQL that is harder
  to read, for a few days of a few places.

## The function

- **FR-001**: `datetime(day, time, zone)` takes a `Date`, a `Time` and a `String`, and gives a `DateTime`. Each argument is a
  literal, a parameter, a value of the session, a member or what is computed. A wrong type is an error at the argument. That
  for a `DateTime` as the day shows `(x in zone tz).date`.
- **FR-002**: Where any of the three is missing, the result is missing, and its type has `?` when one of them has.
- **FR-003**: On PostgreSQL a parameter is written with its type, `CAST($1 AS date)` and `CAST($2 AS time)`. Without a type,
  PostgreSQL refuses `$1 + $2` and `date + '00:00'` (`operator is not unique`). A literal is `TIME '00:00:00'`.
- **FR-004**: The zone is judged as that of `in zone`: a constant that is no name of IANA is `ORM677`; a parameter or a
  session value of another shape, as `-03:00`, throws `TimeZoneNotFoundException` before anything is sent, unless its filter
  is off; a column is guarded in the SQL.
- **FR-005**: **One rule for both odd cases: a time that does not exist, or happens twice, is the later of the two
  instants** that the offsets before and after the change give. This is what PostgreSQL does. So of a midnight or an hour
  that happens twice it is the second, and SQLite gives the same.
- **FR-006**: SQLite calls `goodb_instant`, a deterministic function of the provider, beside `goodb_in_zone` and with its
  `ZoneNames`. SQLite has a `datetime` of its own. It **does not call `TimeZoneInfo.ConvertTimeToUtc`**, which throws for a
  time that does not exist and takes another instant in many zones. It asks for the offsets of the zone a day before and a
  day after the time, takes the instant that shows the time again, and the later one where both or none do.
- **FR-007**: The last `Date` gives the last `DateTime`, and the first the first, at any time and in any zone, on both.
  PostgreSQL holds them as `infinity` and `-infinity`; `goodb_instant` has to do it by itself. No other `Date` of C# leaves
  the range.

## Where it is read

| Place | | Why |
| --- | --- | --- |
| Every clause of a query and of a view; the `where` and the values of a mutation | yes | An expression, as `in zone` |
| The body of a function (103) and of an extension (106) | yes | It computes from its arguments alone |
| A data statement of a migration | yes | It fills a `DateTime` from a `LocalDateTime`. `in zone` runs there today, on both |
| `check`, `index`, `unique`, a policy | no | The rules of a zone change, below: an index would keep the old instant, and a `check` could refuse a copy of the data |
| `@default` | no | It takes a literal, `now()`, a session value or a function of the database |

- **FR-008**: Where it is not read, the error is that of `in zone` there, and says to store the instant in a member.
- **FR-009**: A filter that compares a stored instant with `datetime(…)` uses its index where the arguments do not come from
  the row of that index. Under a policy PostgreSQL does not use it where they come from a joined row, and a `let` before `from` is
  the way (107, FR-035). It needs none of the bounds that the build adds for `(x in zone tz).date` (093, FR-006).

## What came of each case

PostgreSQL 16.14 and 17.12, Npgsql 9.0.3, .NET 10.0.16. "The rule" is that of FR-006, in C#.

| Case | PostgreSQL | `ConvertTimeToUtc` |
| --- | --- | --- |
| New York, 2026-03-08 02:30, does not exist | 07:30 UTC, which shows 03:30 | throws |
| New York, 2026-11-01 01:30, twice | 06:30 UTC, the second | the same |
| São Paulo, 2018-11-04 00:00, does not exist | 03:00 UTC, the first instant of that day | throws |
| São Paulo, 2018-02-17 23:30, twice | 02:30 UTC of the 18th, the second | the same |
| The Azores, 2026-10-25 00:00, a midnight that happens twice | 01:00 UTC, the second | the same |
| Sydney, 2026-10-04 02:30 and 2026-04-05 02:30 | 16:30 UTC of the day before, both | throws; the same |
| Dublin, 2027-03-28 01:30, does not exist | 01:30 UTC | **00:30 UTC**, and does not throw |
| 5.8 million times around each change of 447 zones, 1970 to 2037 | The rule gives the same, but for Monrovia before 1972, whose offset had seconds (093) | differs 16,158 times, throws 39,820 |
| Havana, 2026-11-01 00:30, on two servers with rules of other dates | 04:30 UTC on one, 05:30 UTC on the other | |
| A null in any of the three, typed | null | |
| `'America/Nowhere'` | Error `22023`. On SQLite `ZoneNames` throws, and the statement fails | |
| `'-03:00'` | read as three hours **east**: 12:00 is 09:00 UTC. So FR-004 | |
| `DateOnly.MaxValue`, `MinValue` | `infinity`, `-infinity`; C# reads the last and the first `DateTime` | |
| 9999-12-31 written by another tool, not as `infinity` | An instant of the year 10000 in São Paulo, which C# cannot read; a filter works | |
| `time '24:00'` of another tool | Midnight at the end of the day; `TimeOnly` refuses it, so SQLite fails. GoodbQL has no such literal | |

**The index**, over 200,000 rows of which 1,264 match, with a generic plan. `date + time` and `timezone(text, timestamp)` are
`IMMUTABLE`.

| The zone is | PostgreSQL | SQLite |
| --- | --- | --- |
| A parameter, with or without the guard | `Index Cond` on `until` | `SEARCH`, the function called once |
| A column of a row that is joined, with the guard | `Index Cond` on `(tenant_id, until)` | `SEARCH`, called once |
| A column of the same row | Every row is read | `SCAN`, called 200,000 times, 0.3 s |

**There and back**: `datetime((x in zone tz).date, (x in zone tz).time, tz)` is `x`, except in the first pass of an hour that
happens twice, where it is an hour later: 4 of the 34,945 quarters of an hour of 2026 in New York.

## What proves it

- **SC-001**: The instants of the table come out on both databases, with the zone as a literal, a parameter and a column. The
  midnight of the Azores is among them.
- **SC-002**: Both give the same around each change, from 2000 to 2037, of every zone that has the same rules on both.
- **SC-003**: Under `force_generic_plan` the first query of this page has `Index Cond` on `until`, and `SEARCH` on SQLite.
- **SC-004**: `-03:00` in a parameter throws with nothing sent, and in a column fails the statement, on both.
- **SC-005**: The last and the first `Date` give the same `DateTime` on both, read and in a filter.
- **SC-006**: Each "no" of the places has a test of its error, and a null in each argument one of its result.

In the guides, `datetime` takes the place of the instants computed with `ConvertTimeToUtc`, beside FR-005, what it means for
a midnight that happens twice, and the recipe of #294 for until then. The rule for functions of dates of #294 goes to
`contributing/language.md`.

## Out of scope

The earlier of the two instants, a function for the start of a day, a `LocalDateTime` as the argument (write its `.date` and
`.time`), an offset in place of a zone, arithmetic with dates, and a warning for a constant time that does not exist, since
the rules are those of the server.
