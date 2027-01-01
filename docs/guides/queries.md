# Queries

GoodbQL unit files use the `.goql` extension and hold read `query` units and write `mutation` units. The grammar uses explicit aliases, alias-qualified members, brace-delimited blocks, and C#/TypeScript-style operators. A parameter is written by its name alone, where it is declared and where it is used; `@` belongs to schema annotations and is not used in a unit (`ORM060`).

This guide covers reading data with `query` and `stream query`: aliases, parameters, projections, predicates, arithmetic, text operations, sorting, optional filters, and paging.

## Query

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String @unique;
  name: String;
  created_at: DateTime;
}
-->

<!-- example:define post goql
entity Post {
  id: Uuid @primary;
  title: String;
  summary: String?;
  status: String;
  deleted_at: DateTime?;
  author: User;
}
-->

<!-- example:define order goql
entity Customer {
  id: Uuid @primary;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  total: Decimal;
  placed_at: DateTime;
  due: Date;
  day: Date;
  open: Bool;
}
-->

<!-- example:uses user -->
```goql
query user_by_email(email: String) {
  from u in User
  where u.email == email
  select one u
}
```

A query is `from`, then clauses, then `select`:

```text
from -> (where | let | join | left join | group | order by | skip | take | pick)* -> select [distinct | one]
```

Clauses apply in the order they are written. A clause after `skip` or `take` applies to the rows of the page, which keep their
order as a tiebreaker:

<!-- example:uses order -->
```goql
query cheapest_of_the_biggest() {
  from o in Order
  order by o.total descending
  take 10
  order by o.total
  select o
}
```

`skip` comes before `take`, and neither is repeated without another clause in between (`ORM025`).

Members are always read through their alias, such as `u.email`. See [Names](#names).

## Names

A member has the alias of its entity in front (`p.name`), so a bare name in an expression is never a member. It is a parameter, a
`with` binding, or a name that a clause introduces.

<!-- example:goql
entity Product {
  id: Int @primary;
  name: String;
}
-->
```goql
query search(ids: List<Int>, page: Int, name: String? = null) {
  from p in Product
  where p.name == name when name
  where p.id in ids
  order by p.id
  skip page take 20
  select p
}
```

- **One name, one thing.** A parameter and an alias, a parameter and a `with` binding, or a binding and an alias cannot share a name
  (`ORM064`, naming both). An inner scope does not hide an outer name. The command in the parentheses of a `with` binding is a scope of
  its own, which sees the parameters and the bindings before it, so two bindings may use the same alias inside their parentheses.
- **Unknown names.** A bare name that is none of these is a build error that suggests the closest name in scope (`ORM012`), or
  `p.name` when the entity in scope has that member (`ORM024`).
- **Words of the language** such as `order`, `by`, `from`, `skip`, `take` or `when` can name a parameter: the position decides, as in
  `skip skip take take` or `x.order = order`. `true`, `false`, `null` and `not` cannot, nor `std`, `session` and `pg`
  (`ORM064`).

### A forgotten alias

`where id == id` would compare a parameter with itself and, in a `delete`, remove every row. It does not build:

- a comparison of an expression with itself is an error everywhere, `p.id == p.id` and `contains(s, s)` included (`ORM070`);
- each condition joined by `&&` at the top of a `where` has to read a member, so `id == 1` and `all` alone are errors that suggest the
  alias (`ORM071`). Inside `||` a condition without a member is valid, as in `all || p.owner == owner`, and so is a test that
  [shows a parameter to be there](#where-a-condition-asks-first) for a condition after it, as in `owner is not null && p.owner == owner`;
- in a calculation assigned to a member, a bare name equal to that member is an error when the calculation does not read the member
  itself (`ORM072`): in `p.total = total + amount`, write `p.total` for the member, or give the parameter another name.
  `p.total = total`, `p.total = p.total + total` and `p.total += total` are valid. In an `insert` no member can be read, so the
  parameter needs another name.

The conditions of a schema `check` name members without an alias and have no parameters; these rules do not apply to them.

## Parameters

The generated method declares the parameters in the order of the unit, so every parameter without a default comes before those with one
(`ORM063`). `List<T>` declares a list, which becomes an `IReadOnlyList<T>`. A parameter cannot start with `__`
(`ORM117`) or be declared twice (`ORM130`).

Two marks say two things. `?` says that the value may be missing, as in a member. `=` says what the parameter is when the caller
leaves it out:

<!-- example:uses user, post -->
```goql
query posts_with(status: String?, title: String? = null, size: Int = 20) {
  from p in Post
  where p.status == status when status
  where p.title == title when title
  order by p.id
  take size
  select p
}
```

```csharp
PostsWith(string? status, string? title = null, int size = 20, CancellationToken cancellationToken = default)
```

- `= null` needs the `?`. `Int? = 20` is allowed, and takes `null` too.
- Any other default is a number, a text, `true` or `false`, of the type of the parameter. Dates, `Uuid`, `Json`, `Bytes`, the
  key of an entity and a type of yours take only `null`. A value that C# cannot hold in that type is `ORM001`.
- A list of values is missing only as `List<Int>? = null`, for a filter that is left out. No other collection of values is
  (`ORM333`).
- A parameter of a mutation has no default (`ORM062`). See [writing a missing value](mutations.md#writing-a-missing-value).

## Parameters Compared With Values

A parameter has a type that compares with what it meets, in `where` and everywhere else an expression is written, or the
unit is `ORM058` (`ORM048` for a `DateTime` with a `LocalDateTime`): the member's own type, two numbers or two texts.
As in C#, a `Decimal` is not compared with a `Float` or a `Double`. A `Json` or `JsonText` parameter also compares with a
`String` or `Char` member, and a `String` that holds a JSON document with a `Json` member; a `Char` does not. This is wider
than what an assignment takes: `a.count == x` accepts a `Long` for an `Int`.

## Projection Query

<!-- example:uses user -->
```goql
query user_contacts(since: DateTime) {
  from u in User
  where u.created_at >= since
  order by u.email ascending
  select {
    u.id
    u.email
  }
}
```

`select u` returns full entities. `select { ... }` returns a distinct generated projection type with exactly the selected members.

## Predicates

From the tightest to the loosest: `.member` and `in zone`; `!` and unary `-`; `*` `/` `%`; `+` `-`; comparison (with `in`, `is` and
`like`, which do not chain); `&&`; `||`; `??`; `c ? a : b`. Parentheses group.

How far an expression goes is limited, so that the compiler and both databases can run it, in `where`, `select`, assignments,
`order by` and `check` alike (`ORM001`):

- parentheses, `!`, signs, `??`, `?:` and the arguments of a function nest at most 128 deep;
- a chain such as `a && b && c` or `a + b + c` makes an expression at most 512 levels deep, so about 500
  operations in a row. A longer list of values is written `x in [...]` or passed as a list parameter.

The limits are those of one expression. Repeated `where` clauses are joined by `AND` and not counted together, and SQLite
refuses a statement whose conditions are more than 1000 levels deep.

| Form | Meaning |
| --- | --- |
| `==` `!=` `<` `<=` `>` `>=` | Comparison of members, parameters and literals of compatible types. |
| `a && b`, `a \|\| b`, `!(a)` | Logic. `!` applies to a boolean member, to a call that returns `Bool`, or to parentheses. |
| `x is null`, `x is not null` | Whether a value is missing. `== null` is an error. |
| `x in [1, 2]`, `x not in ids` | Membership in a literal list or in a list parameter. |
| `"text"`, `42`, `1.5`, `true` | Literals. Text takes `\"`, `\\`, `\n`, `\r` and `\t`. |
| `at in zone "UTC"`, `at in zone tz` | [What the clocks of a time zone show](#the-day-of-an-instant) at a `DateTime`, a `LocalDateTime`. |
| `datetime(day, "00:00", tz)` | [The instant of a date and a time of a place](#the-instant-of-a-date-and-a-time), a `DateTime`. |
| `now()` | [The instant by the clock of the database](#now), a `DateTime`. |

`where` may be repeated, and every clause applies:

<!-- example:uses user, post -->
```goql
query posts_to_review(author: String) {
  from p in Post
  where p.status == "draft" || p.status == "review"
  where p.author.email == author && p.deleted_at is null
  select p
}
```

Comparisons with a missing value follow SQL: `p.status != "draft"` does not return a row without a status. This differs from C#.

A condition may navigate references, such as `p.author.email`. A reference that is absent on a row does not drop the row when
another side of `||` matches.

`in` sends a list parameter as one value, so the statement is the same for any number of items. An empty list matches nothing, and
`not in` with an empty list matches everything.

### Literals of `Uuid`, dates, times and JSON

A text is a `Uuid`, a date, a time or a JSON document where the other side of a comparison, or the member it is stored in, has that type:

<!-- example:uses order -->
```goql
query recent_orders() {
  from o in Order
  where o.placed_at >= "2024-03-01T00:00:00-03:00" && o.due in ["2024-03-05", "2024-03-06"]
  where o.customer.id != "0f8fad5b-d9cb-469f-a165-70867728950e"
  select o
}
```

| Type | Written as | Other text |
| --- | --- | --- |
| `Uuid` | 32 hexadecimal digits, in any case, with or without hyphens or braces: `"0f8fad5b-d9cb-469f-a165-70867728950e"` | `ORM270` |
| `DateTime` | ISO 8601 **with** an offset: `"2024-01-31T13:45:00Z"`, `"2024-01-31 10:45:00.5-03:00"` | `ORM271` |
| `LocalDateTime` | ISO 8601 **without** an offset: `"2024-01-31T13:45:00"` | `ORM272` |
| `Date` | `"yyyy-MM-dd"` | `ORM273` |
| `Time` | `"HH:mm"` or `"HH:mm:ss"`, with up to seven decimals | `ORM274` |
| `Json`, `JsonText` | A JSON document, with `\"` before each of its quotes: `"{\"name\": \"Ada\"}"` | `ORM290` |

The text is checked when the project is built, and a custom scalar takes the literals of its type. The value is bound as a
parameter of the type would be, so it finds the rows that a parameter wrote and the other way around, on both databases. A fraction of
a second is kept to the microsecond, and a `DateTime` is the instant it says, whatever its offset.

It works in every comparison (`==`, `!=`, `<`, `<=`, `>`, `>=`, `in`, `not in`), in `c ? a : b` and `??`, and in the values of
`insert` and `update`. A `JsonText` has no comparison, so a text compared with one is `ORM041` whatever it says.

A JSON document is any JSON value, such as `"[1, 2]"`, `"true"` or `"\"text\""`. Its backslashes are those of GoodbQL first: the
JSON escape `\n` is written `\\n`. A `Json` refuses what `jsonb` cannot hold: `\u0000`, half of a surrogate pair, and a number with more than 131072
digits before the point or 16383 after it, once its exponent has moved the point (`1e131072`, `1e-16384`). A zero has no
digits before the point, so `0e1000000` is taken; its decimals count, and no exponent goes beyond 1073741823. A
`JsonText` keeps any number. A `Json` is compared
as a parameter with the same text is: PostgreSQL compares documents, so the order of keys and the spaces do not count, and
SQLite compares the texts.

A value that an `insert` or an `update` assigns directly, not computed, is refused with the codes of the
[schema](schema-basics.md): `ORM046` for a `DateTime`, `ORM050` for a `LocalDateTime`, `ORM058` for the others, a JSON document included. Two literals
compared with each other are texts.

### `now()`

`now()` is the instant by the clock of the database, compared and computed with as a `DateTime`:

<!-- example:goql
entity Session {
  id: Uuid @primary;
  expires_at: DateTime;
  closed_at: DateTime?;
}
-->
```goql
query expired_sessions() {
  from s in Session
  where s.expires_at < now()
  select s
}

mutation close_expired() {
  update Session s
  where s.expires_at < now()
  set { s.closed_at = now() }
}
```

It goes where a `DateTime` goes: `where`, a computed value such as `s.closed_at ?? now()`, and an assignment. An
assignment of `now()` alone also takes a `String`, as [Values The Schema Fills](types-and-constraints.md#datetime) says. It
is no `LocalDateTime` (`ORM048`), `Date` or `Time`, it takes no arithmetic, and a `@check` does not read it: SQLite takes no
clock in a constraint. As any condition, one must read a member of the row (`ORM071`).

The two databases agree within a statement and not within a transaction:

| Two `now()` in | PostgreSQL | SQLite |
| --- | --- | --- |
| One statement, on every row | The same instant | The same instant |
| Two statements of one transaction, such as the commands of an [`atomic`](sessions-and-transactions.md#all-or-nothing-atomic) block | The same instant: that at which the transaction began | Each statement reads the clock again |
| Two transactions | Each has its own | Each has its own |

So on PostgreSQL, inside a long transaction, `now()` stays behind: a row that was written with a later time of the
application, or committed by others since the transaction began, can be after it. SQLite's clock stops at the millisecond
while a `DateTime` holds microseconds, so a value written less than a millisecond before can also be after `now()`.
Do not rely on `==` with `now()`.

The clock is that of the database: the machine of the server for PostgreSQL, the process itself for SQLite. The time zone
of the session changes nothing, because a `DateTime` is an instant.

### The Day Of An Instant

A `DateTime` is an instant, which is one day in São Paulo and the next one in Tokyo. `in zone` says where, and gives the
`LocalDateTime` that the clocks of that place show:

<!-- example:goql
entity Sale {
  id: Uuid @primary;
  sold_at: DateTime;
  amount: Decimal;
}
-->
```goql
query sales_by_day(tz: String) {
  from s in Sale
  let local = s.sold_at in zone tz
  group s by day = local.date into g
  order by g.day
  select { g.day; total = sum(from s in g select s.amount) }
}

query sales_by_month() {
  from s in Sale
  let local = s.sold_at in zone "America/Sao_Paulo"
  group s by local.year, local.month into g
  order by g.year, g.month
  select { g.year; g.month; total = sum(from s in g select s.amount) }
}
```

| Type | Members |
| --- | --- |
| `LocalDateTime` | `date` (a `Date`), `time` (a `Time`), `year`, `month`, `day` and `hour` (each an `Int`) |
| `Date` | `year`, `month` and `day` (each an `Int`) |
| `DateTime` | None: `s.sold_at.date` is `ORM678`. No zone is assumed, neither UTC nor that of the server. |

- The zone is a literal, a parameter, a member (`s.shop.tz`) or a value of the session (`session.tz`). It is a name of IANA,
  such as `America/Sao_Paulo` or `UTC`, and neither an abbreviation (`BRT`), an offset (`-03:00`) nor a file under
  `posix/` or `right/`.
- A constant that names no zone, written after `in zone` or in the `let` that is named there, is a build error (`ORM677`).
  A value that names none is refused when it is used, on both databases, so that an offset is never read with its sign the
  other way round, as PostgreSQL would read `-03:00`.
- `TimeZoneNotFoundException` comes before anything is sent where the zone is a parameter or a value of the session,
  also through a `let`. It judges the shape of the name: an offset (`-03:00`), a text of POSIX (`XYZ+3`) or an
  abbreviation (`BRT`). `Etc/GMT+3` and `UTC` are names of IANA. The zone of a filter that is off (`when`) is not judged.
- Any other zone is refused too, no later than by the statement that uses it: a column, an expression (`s.shop.tz ?? tz`)
  or what a `with` returns. So is a name that looks right and that the database does not know (`America/Nowhere`),
  wherever it comes from. The statements before it may have run: write `atomic` where none of them may stay.
- Write a name as IANA does. Another case of it (`america/sao_paulo`) is taken by one database or machine and refused by
  another.
- A member of the result is read in parentheses, `(s.sold_at in zone tz).date`, or through a `let`.
- Where the instant or the zone is missing, so is the result, and a member of a missing value is missing.
- A `check`, a policy and an index take neither `in zone` nor these members.
- A list parameter may be called `zone`: `s.id in zone` still looks in it.

**Where the rules of the zones come from.** On PostgreSQL, from the server. On SQLite, from the machine that runs the
application, by `TimeZoneInfo`. An image without `tzdata`, as many small ones are, knows no zone but `UTC`, and the statement
fails: install the package. Two machines with different versions of these rules may give different days where a country
changed its own. In the years before standard time, when the offset of a place had seconds, PostgreSQL counts them and
`TimeZoneInfo` leaves them out.

`DateTime.MinValue` and `DateTime.MaxValue` are `-infinity` and `infinity` on PostgreSQL. These have a `date`, but reading
another member of them fails or gives no value there.

**A filter by the day uses the index of the instant.** Where a `where` compares the `date` of a stored instant with a day,
by `==`, `<`, `<=`, `>` or `>=`, the statement also bounds the instant itself, in UTC and with room for every zone. The index
of the column then finds the few days around, and the condition chooses among them:

<!-- example:goql
entity Sale {
  id: Uuid @primary;
  sold_at: DateTime;
  amount: Decimal;
}
-->
```goql
query sales_of_day(tz: String, day: Date) {
  from s in Sale
  let local = s.sold_at in zone tz
  where local.date == day
  select s
}
```

It is so in the `where` of a query, of an `update` and of a `delete`, for a condition that has to hold: not for one under `||`
or `!`, not for `!=`, and not in a `where` that comes after `take`, `pick` or `group`, whose rows no index has. The day is a parameter or a value that is the same for every row, not a member of the row, a query in
parentheses or a function of the database. The other members, as `local.year`, are computed for every row. A zone has a
range where it is a column of a table that is read or the same for every row: one from a function of the database or a query, or computed from a
column, as `s.shop.tz ?? tz`, has none.

A zone that the database does not know is refused although no row is near the day, where the zone is the same for every row. A
wrong name in a column (`in zone s.zone`) is refused only if its row is among those that the bounds leave.

To read no more than the day, compare the column with [the two instants where it begins and ends](#the-instant-of-a-date-and-a-time).

### The Instant Of A Date And A Time

`datetime(day, time, zone)` goes the other way: from a date and a time of a place to the instant, a `DateTime`. The day is a
`Date`, the time a `Time` and the zone a `String`, each a literal, a parameter, a value of the session, a member or what is
computed from them. The start of a day is its midnight:

<!-- example:goql
entity Tenant {
  id: Uuid @primary;
  tz: String;
}

entity Pass {
  id: Uuid @primary;
  tenant: Tenant;
  until: DateTime;

  rules {
    index(tenant, until);
  }
}
-->
```goql
query valid_passes(tenant: Tenant, day: Date) {
  from p in Pass
  where p.tenant == tenant && p.until > datetime(day, "00:00", p.tenant.tz)
  select p
}

query passes_that_end(begins: Date, ends: Date, tz: String) {
  from p in Pass
  where p.until >= datetime(begins, "00:00", tz) && p.until < datetime(ends, "00:00", tz)
  select p
}
```

**An end that is exclusive is compared so, and not by its day.** Where a row says until when it holds, and the end of the 10th
is kept as midnight of the 11th, that instant has the date of the 11th. `(p.until in zone tz).date >= day` then gives the row
on the 11th too, when it no longer holds.

- The filter uses the index of the instant, where the arguments do not come from the row of that index: a parameter, a literal,
  a value of the session, or a member of another row, as `p.tenant.tz` here. Under a policy, a member of another row is the exception:
  see below.
- **Where the clocks change, it is the later of two instants**, on both databases. A time that they skip is read as if they had not
  changed yet: in New York, `02:30` of 2026-03-08 is `03:30` there, 07:30 UTC. A time that they show twice is the second one: `01:30`
  of 2026-11-01 is 06:30 UTC, and not 05:30.
- **A midnight that happens twice is the second too.** Where the clocks go back over midnight, as in the Azores each October, the
  first hour of that day is before `datetime(day, "00:00", tz)`. Where they skip midnight, as São Paulo did until 2018, the day
  begins at 01:00 and `datetime` gives that instant.
- The zone is [that of `in zone`](#the-day-of-an-instant): a name of IANA, `ORM677` for a constant that is none, and an exception
  or a statement that fails for a value that is none. The rules of the zones come from the same places, so the two databases
  may give different instants where these differ: in the years before 1972 for some zones.
- Where the day, the time or the zone is missing, so is the result.
- `DateOnly.MinValue` gives `DateTime.MinValue` and `DateOnly.MaxValue` gives `DateTime.MaxValue`, at any time and in any zone.
- A `LocalDateTime` is given by its parts, `datetime(v.at.date, v.at.time, tz)`.
- A `check`, a policy, an index, a key and a `@default` do not take it, because the rules of a zone change: the value would be that
  of the old ones. Store the instant in a member, with `s.until = datetime(day, time, tz)` in a mutation.

**Under a policy, PostgreSQL uses no index for a function of another row.** For a role that a [policy](multi-tenancy.md) holds, it
evaluates the policy before a function that reads a row, as `datetime(day, "00:00", p.tenant.tz)` does. The filter of `valid_passes` then
reads all the passes of the tenant and computes the instant for each: over 20,000 rows, half a second and not half a millisecond. The
result is right, and the build does not warn about it. Name the instants with a `let` [before `from`](shapes-joins-and-subqueries.md#before-from),
which are two values for the whole query, and the index serves both limits:

<!-- example:goql
entity Tenant {
  id: Uuid @primary;
  tz: String;
}

entity Pass {
  id: Uuid @primary;
  tenant: Tenant;
  until: DateTime;

  rules {
    index(tenant, until);
  }
}
-->
```goql
query passes_that_end_on(tenant: Uuid, day: Date, next: Date) {
  let tz = max(from t in Tenant where t.id == tenant select t.tz)
  let begins = datetime(day, "00:00", tz)
  let finish = datetime(next, "00:00", tz)
  from p in Pass
  where p.tenant.id == tenant && p.until >= begins && p.until < finish
  select p
}
```

Where each row has a zone of its own, compare the day, `(p.until in zone p.tenant.tz).date == day`: the build adds
[bounds](#the-day-of-an-instant) that the index serves under a policy too.

**Before 0.1.0-alpha.7**, on PostgreSQL alone, two functions of the database give the same instant:

```goql
module dates

function local_at(day: Date, time: Time): LocalDateTime = postgres::"pg_catalog.datetime_pl"
function instant_of(zone: String, local: LocalDateTime): DateTime = postgres::"pg_catalog.timezone"
```

Another module calls `dates.instant_of(t.tz, dates.local_at(day, time))`. Nothing judges the zone there: PostgreSQL reads `-03:00` as
three hours *east*, and gives a wrong instant with no error. Write `datetime` in its place.

## Arithmetic

`+ - * / %` and unary `-` work on numbers, in `where`, in the members of `select { … }`, in `order by` and on the right side of an
assignment. A `check` constraint computes too, with [its own limits](types-and-constraints.md#check-constraints). The result type is the one C# would give:

| Operands | Result |
| --- | --- |
| `Byte`, `Short`, `Int` with each other | `Int` |
| `Long` with `Byte` … `Long` | `Long` |
| `Float` with `Byte` … `Float` | `Float` |
| `Double` with `Byte` … `Double` | `Double` |
| `Decimal` with `Byte` … `Long` or `Decimal` | `Decimal` |
| `Decimal` with `Float` or `Double` | build error, in arithmetic and in comparisons |
| `Date` with a number of days, or two `Date` | [a `Date`, or the days between](#days-of-a-date) |
| `Char`, `Bool`, `Uuid`, `DateTime`, `LocalDateTime`, `Time`, JSON | build error |

- Unary `-` gives `Int` for `Byte`, `Short` and `Int`, and the operand's type otherwise.
- A number literal takes the type of the other side when its value fits; otherwise a whole number is an `Int`, `Long` or `Decimal`, and a
  number with a fraction a `Double`.
- Integer division truncates towards zero, and `%` takes the sign of the dividend. A zero divisor of an integer, written or computed from literals (`1 - 1`), or a literal one of a `Decimal`, is a
  build error. `%` of a `Float` or `Double` is a build error.

### Days Of A Date

A `Date` takes days: `day + n` and `day - n` are a `Date`, and `last - first` is the `Int` of the days between them, negative where
`last` comes first.

<!-- example:goql
entity Booking {
  id: Uuid @primary;
  starts: DateTime @index;
  first_day: Date;
  last_day: Date?;
}
-->
```goql
query bookings_of_day(day: Date, tz: String) {
  from b in Booking
  where b.starts >= datetime(day, "00:00", tz) && b.starts < datetime(day + 1, "00:00", tz)
  order by b.starts
  select { b.id; nights = b.last_day - b.first_day }
}

mutation stay_longer(booking: Uuid, days: Int) {
  update Booking b where b.id == booking set { b.last_day += days }
}
```

The window of a day above, from its midnight to the next one, takes the one parameter and uses the index of `starts`. So do
`where b.first_day >= day + 1` and `where local.date == day + 1`, with an index of theirs.

- The `Date` is on the left, and the number is an `Int` or a `Short`. `1 + day`, a `Long`, a `Decimal`, `day + day` and `day * 2` are
  `ORM065`, which says what to write.
- **A `DateTime`, a `LocalDateTime` and a `Time` take no number and have no difference** (`ORM065`): it could be of days, hours or
  seconds. Write `(b.starts in zone tz).date + 1` or `b.local.date + 1`, or
  [a duration](#hours-minutes-and-seconds-of-an-instant), as in `b.starts + hours(1)`.
- Where one side is missing, so is the result.
- **A day out of the calendar of C# is never a null, and the two databases differ there.** PostgreSQL goes on with the year 10000: a
  `where` compares with it as it should, a write stores it, and C# fails where it reads it. SQLite fails the statement, in a `where` too,
  and for any result out of 0001-01-02 to 9999-12-30. On PostgreSQL the day after 9999-12-30 is read as `DateOnly.MaxValue`, but is
  not equal to it in a query.
- `DateOnly.MaxValue` and `DateOnly.MinValue` stay what they are with any number of days, so a period without an end still has none.
  The days between one of them and another day fail the statement: give such a row another value first, as in
  `b.last_day == "9999-12-31" ? null : b.last_day - b.first_day`.
- A `check`, a computed member and an index over one take it, with the same errors: a row whose result fails is refused,
  which past the ends of the calendar SQLite alone does. SQLite computes with functions that the provider registers on every connection
  (`goodb_add_days`, `goodb_days_between`), so another tool that writes to such a table, or reads a `view` that computes one, needs them.
- There are no months and no years to add.

### Hours, Minutes And Seconds Of An Instant

A `DateTime` and a `LocalDateTime` take a duration, `seconds(n)`, `minutes(n)` or `hours(n)`, with `+` and `-`. The result is an instant
of the same type.

<!-- example:goql
entity Lease {
  id: Uuid @primary;
  until: DateTime @index;
  grace: Int?;
}
-->
```goql
mutation extend(lease: Uuid, by: Int) {
  update Lease l where l.id == lease set { l.until += minutes(by) }
}

query expired() {
  from l in Lease
  where l.until < now() - seconds(30)
  order by l.until
  select { l.id; closes = l.until + hours(1); frees = l.until + minutes(l.grace) }
}
```

- **Leave the member alone, for its index.** The index of `until` serves `l.until < now() - seconds(30)`. It does not serve
  `l.until + seconds(30) < now()`, which computes a value for every row. Where the number is in the row, as in
  `l.starts + minutes(l.length)`, make it a [computed member](advanced-units.md#computed-members-of-a-row) with an index over it, and read the member (`l.ends`):
  PostgreSQL does not use that index for the sum written out in the query.
- The instant is on the left, and `n` is an `Int` or a `Short`, which may be negative. A `Long`, a `Decimal` and `minutes(5) + l.until`
  are `ORM065`, which says what to write.
- **A duration is no value.** No member, parameter, `let` or `select` holds one: pass the number. Two are added one after the other, as
  in `l.until + hours(1) + minutes(30)`.
- **There is no `days(n)`**: a day of a place has 23 or 25 hours where its clocks change. Write
  `datetime(day + 1, "00:00", tz)` for the next day of a place, and `hours(24)` for 24 hours.
- A `Date` takes [days](#days-of-a-date), and a `Time` takes nothing: it has no day to go on to.
- An hour of a `LocalDateTime` is one of the clock on the wall, which knows of no change of the clocks.
- Where the instant or the number is missing, so is the result, and its C# type is optional.
- **An instant out of the calendar of C# is never a null, and the two databases differ there**, as for a `Date`. PostgreSQL goes on
  with the year 10000: a `where` compares with it, a write stores it, and C# fails where it reads it. SQLite fails the statement, in a
  `where` too, and for a result that is the first or the last instant itself. `DateTime.MaxValue` and `DateTime.MinValue` stay what
  they are with any duration, so a lease without an end still has none.
- A `check`, a computed member, one that is `@stored` and an index over one take it: `check(until >= starts + minutes(5))`. SQLite computes with
  `goodb_add_seconds`, which the provider registers on every connection, so another tool that writes to such a table, or reads a
  `view` that computes one, needs it.
- A function of your module named `minutes` [comes first](#the-functions-of-the-language), and `std.minutes(n)` is that of the language.

### Computations over literals

A computation of whole numbers alone has to stay in the type it is computed in, as C# requires (CS0220): otherwise it is a
build error, `ORM065` in a unit and `ORM132` in a `check`. That holds for every step and for a sign, so both
`2000000000 * 2` and `-(-2147483647 - 1)` are refused where they are computed as an `Int`. The type is that of the
computation: with a `Long` member `big`, `big < 2000000000 * 2` is computed as a `Long`, and beside a `Double` member
`d < 2000000000 * 2` is computed as a `Double`, so both are accepted. In a `check`, a step of whole numbers that fits
its type stays in it: in `d < 1000000000 * 2 * 2` the first product is an `Int`, the second is computed from it, and the
check is refused. Write `2.0` to compute in a `Double`.

No suffix writes a `Long`. A whole number beyond `Int` is one, so write the result (`4000000000`) where a `Long` is taken,
such as in a member of `select { … }` or beside a `Long` member. An `Int` cannot hold it at all. No whole type is wider
than `Long`.

### Decimal

Both databases give the same digits. `+ - * %` are exact, and `/` is rounded to 12 decimal places, half away from zero. A computed value
that is stored or returned is rounded, only when it is longer, to the 28 significant digits a `decimal` holds. SQLite computes with
functions the provider registers on every connection (`goodb_decimal_*`), so SQL run by another tool on the same file does not have them.

A whole number compared with a `Decimal` is compared exactly, as in C#: `a.n == x` with `x = 1.0000000000000000001` is false for `n = 1`.
A whole number compared with a `Float` or a `Double` is converted to it first, as in C#: `a.n == x` with a `Float` `x = 16777216` is
true for `n = 16777217`. SQLite has no single precision, so the provider registers the function `goodb_single` for it; a `check` that
compares an `Int` or a `Long` column with a `Float` uses it, and another tool writing to such a table needs it too.

A `check`, `min`, `max`, `range` or `one_of` of the schema that makes such a comparison now writes the conversion in its definition, so the
next `EnsureCreated` or migration that creates it writes it. A constraint that exists stays as it is until you replace it,
with a `sql` block of a migration.

On SQLite, an equality or `in` with an integer column still uses the column's index; `<`, `<=`, `>`, `>=` between an integer column and a
`Decimal` do not.

### Where The Databases Differ

| Case | PostgreSQL | SQLite |
| --- | --- | --- |
| Integer beyond the range of its type | The statement fails, for a `Byte` too, which is a `smallint`. | Stored or computed in 64 bits; reading it as the member's type fails. |
| Integer or real divided by zero | The statement fails. | NULL: a `where` drops the row, a required column refuses it, an optional one stores it, and a required selected value fails to read. |
| `Decimal` divided by zero | The statement fails. | The statement fails. |
| `Float` | Single precision. | Double precision: the last digits can differ. |
| Writing a `Float` or `Double` NaN | Stored. | The call throws. |
| Writing text with a NUL character | The call throws. | Stored. |
| Writing text with an unpaired surrogate | The call throws. | Stored with U+FFFD in its place, without an error. |
| `-0.0` in a `Float` or `Double` | Read back as written. | Read back as `0.0`. |
| Scale of a `Decimal` | Kept: `1.50` is read back as `1.50`. | Not kept: `1.50` is read back as `1.5`, and `100` as `100.0`. The values are equal. |

## Casts

`value as Type` says another type for a value. What converts by itself, as an `Int` with a `Long` or a `Decimal`, needs none.

```goql
entity Part {
  id: Uuid @primary
  number: Int
  code: String
  done: Int
  total: Int
}

query part_rates() {
  from p in Part
  where p.total != 0
  select {
    rate = p.done as Decimal / p.total      # 1 / 3 is 0 with Int, and 0.333… with Decimal
    label = "A-" + (p.number as String)     # a number does not join a text by itself
    number = p.code as Int                  # Int?: null when the text is no whole number
  }
}
```

It binds tighter than every operator, and needs no parentheses as the argument of a function: `length(p.number as String)`.

| From | To | Result |
| --- | --- | --- |
| a number | a wider number that holds every value of it | the same value |
| `Short`, `Int`, `Long` | `String` | its digits |
| `Uuid` | `String` | lower case, with hyphens |
| `String` | a number, `Uuid`, `Bool`, `Date` | always optional: null when the text is not one |
| a `scalar` | its base, and back | the same value; the rules of the scalar are not checked |

**No cast fails when the statement runs**, and null stays null. A text is a value only when it is written as Goodb writes it, on both
databases: `42`, `-1.50`, `true`, `2026-12-30`, a `Uuid` in lower case with hyphens. Spaces, `+`, thousands, zeros in front (`007`),
exponents (`1e3`), `-0`, a number beyond the range of the type and a day that there is not are null. A text for a `Float` or a `Double`
has at most 1,100 characters.

A text that is cast to a `Decimal` and stored is a value that the database computes, so PostgreSQL rounds it to the scale of its column.

Everything else is `ORM668`, which says what to write instead:

- **What may lose something**: a `Long` or a `Decimal` to `Int`, and also `Int` to `Float`, and `Long` to `Float` or `Double`, which
  do not hold every value.
- **`Decimal`, `Float` and `Double` to `String`**: the two databases do not write the same digits. Select the number, and write it in C#.
- **`DateTime` to `Date`**: the day depends on the time zone. Write `(s.sold_at in zone tz).date`
  ([the day of an instant](#the-day-of-an-instant)), and `datetime(day, "00:00", tz)` for the way back.
- **A scalar to a type that is not its base**: go through the base, as in `(p.quantity as Int) as String`.

A cast to the type that the value has already is `ORM669`. `as` is not taken in a `check`, a policy, an index, a `@default` or a
migration (`ORM674`), and the item of a `Map` is cast in parentheses: `(p.labels["size"]) as Int`. The item is of the base of a scalar, as the C# type of
the map is.

**`count` counts rows, whatever they select.** `count(from x in g select x.used_at)` counts those where `used_at` is null too: it is
no `count(column)` of SQL. To count only the rows that have a value, say so with `where x.used_at is not null`:

| GoodbQL | SQL on PostgreSQL |
| --- | --- |
| `count(from x in g select x.used_at)` | `CAST(count(*) AS integer)` |
| `count(from x in g where x.used_at is not null)` | `CAST(count(*) FILTER (WHERE "c"."used_at" IS NOT NULL) AS integer)` |

SQLite gets the same without the `CAST`.

**Some aggregates are computed in the type that is asked for.** `count(…)` is an `Int`, and fails beyond 2,147,483,647 rows;
`count(…) as Long` does not. So are `sum` of an `Int`, a `Short` or a `Byte` `as Long`, `sum` of a `Long` `as Decimal`, and `sum` and
`average` of a `Float` `as Double`. Another type still goes through the aggregate's own first: a `sum` of an `Int` `as Decimal` can
still overflow an `Int`. Write the cast at the call: `let n = count(g) as Long`, and not `n as Long` after a `take`.

**A column under a cast does not use its index.** `where p.number as String == text` reads every row; to find a row by a number, compare
the column with a parameter of its own type.

## Text

| Form | Meaning |
| --- | --- |
| `a + b` | Concatenation of `String` and `Char`, at least one a `String`. |
| `contains(s, x)`, `starts_with(s, x)`, `ends_with(s, x)` | `x` taken literally, case-sensitive. An empty `x` matches every text that is not missing. |
| `s like "a%_"` | A **literal** pattern, case-sensitive: `%` is any run, `_` one character, `\\%`, `\\_`, `\\\\` are themselves. A parameter is a build error. |
| `lower(s)`, `upper(s)` | SQLite changes ASCII letters only (warning `ORM066`); PostgreSQL follows the collation of the database. |
| `trim(s)` | Removes what C# `char.IsWhiteSpace` accepts. |
| `length(s)` | An `Int` counting code points, not the UTF-16 units of C#. Of a `Bytes`, its bytes. |

Where the first argument is missing, so is the result. These are [functions of the language](#the-functions-of-the-language).

Concatenation follows SQL: if **either side is missing, the result is missing**. C# would treat it as empty text. Write
`(u.nickname ?? "") + u.name` to get that.

## The Functions Of The Language

`upper`, `lower`, `trim`, `length`, `starts_with`, `ends_with`, `contains`, `has_key`, `now`, `datetime`,
`seconds`, `minutes` and `hours` are called by name, with no declaration, and a value has no methods.

| Function | Takes | Gives |
| --- | --- | --- |
| `upper(text)`, `lower(text)`, `trim(text)` | a `String` | `String` |
| `starts_with(text, sought)`, `ends_with(text, sought)`, `contains(text, sought)` | two `String` | `Bool` |
| `length(value)` | a `String` or a `Bytes` | `Int` |
| `has_key(map, key)` | a `Map` and a key of it | `Bool` |
| `now()` | nothing | `DateTime` |
| `datetime(day, time, zone)` | a `Date`, a `Time` and a `String` | `DateTime`, [the instant of a place](#the-instant-of-a-date-and-a-time) |
| `seconds(n)`, `minutes(n)`, `hours(n)` | an `Int` or a `Short` | [a duration](#hours-minutes-and-seconds-of-an-instant), beside an instant alone |

- **Your own function comes first.** In a module that declares `function lower(value: String): String = "lower"`, `lower(x)` is
  that one, and `std.lower(x)` is the one of the language. `std.` may be written everywhere.
- **The names are free** for everything that is no function: a parameter `now: DateTime` is `now`, and `now()` is the clock.
- `std`, `session` and `pg` name no module, row, `let`, `with` binding, lambda or parameter (`ORM064`): a `.` after them starts
  a name of the language.
- `upper`, `lower`, `trim` and `length` may be a key of an [index](types-and-constraints.md#an-index-over-a-function). A `check` and
  a policy call none of them. A `check` takes a duration beside an instant.
- `contains` is of a text. A collection of values is searched with `x in p.tags`.

## Choices

`c ? a : b` takes a `Bool` condition and two values of one type, or numbers of which one converts implicitly to the other. A missing
condition takes `b`. `a ?? b` gives `a`, or `b` when `a` is missing; `a` must be able to be missing unless it is a `String`. It is also
written in a [check and a policy](types-and-constraints.md#check-constraints), and `a.x ??= b` assigns it
([Assigning Only What Is Missing](mutations.md#assigning-only-what-is-missing)).

One of the two values of a `? :` may be `null`. The other one gives the type, and the result may be missing, as an optional member may:

<!-- example:goql
entity Ticket {
  id: Int @primary
  state: String
  deadline: DateTime
}
-->
```goql
function while_open(state: String, deadline: DateTime) { state == "Open" ? deadline : null }

query deadlines() {
  from t in Ticket
  order by t.state == "Open" ? t.deadline : null, t.id
  select { t.id; due = while_open(t.state, t.deadline) }      # due: DateTime?
}
```

It goes wherever a value is computed, and may be nested: `a ? (b ? x : null) : null`. A comparison with a result that is missing is
missing too, so a `where` leaves the row out, and `??` gives it a value. Two values that are `null` are refused (`ORM065`), since
nothing gives the type.

## Order

`order by` takes any sortable expression that reads at least one member, each key `ascending` (the default) or `descending`:

<!-- example:uses user, post -->
```goql
query posts_by_weight(bonus: Int) {
  from p in Post
  order by p.author.name, length(p.title) * 2 + bonus descending, p.summary ?? p.title
  select p
}
```

A member may be reached through references. A key that can be missing
(an optional member, one behind an optional reference, a `Type?` parameter, or an expression with such an operand) follows the same rule. A missing value sorts as in C# `OrderBy` on every
database: first when ascending, last when descending.

PostgreSQL does the opposite by itself, so for such a key the SQL says `NULLS FIRST` or `NULLS LAST`. An index with the default
order cannot serve such a clause, and PostgreSQL sorts the rows instead. Required members, and SQLite, are not affected.

The clause is left out where the `where` shows that the member is there, which changes no row and no order:

<!-- example:goql
entity Item {
  id: Uuid @primary
  shop_id: Uuid
  published_at: DateTime?

  rules { index(shop_id, published_at desc, id desc) }
}
-->
```goql
query newest(shop: Uuid, since: DateTime) {
  from p in Item
  where p.shop_id == shop && p.published_at >= since      # an item without a date does not pass
  order by p.published_at descending, p.id descending     # so PostgreSQL reads four rows of the index
  take 4
  select { p.id }
}
```

What shows it is a comparison of that very member, also `as` another type of number, with `==`, `!=`, `<`, `<=`, `>` or `>=`, an `in`, or
`is not null`, alone or joined by `&&`. Everything else keeps the clause:

- A row without the value may pass a side of an `||` or of an `or where`, a condition under `!`, one with a `when`, and a `not in` of a list
  parameter, which may be empty. It may pass the `on` of a `left join` too, which gives the row of the left without one of the right.
- No such row passes the `on` of a `join`, a `like`, a `not in` of written values, or the comparison of a whole number with a type that it is
  converted to, as a `Decimal`, but Goodb does not judge them.
- A `where` before a `take` or a `pick` is not read for an `order by` after it, and a key that is an expression always has the clause.

Which index serves which query on PostgreSQL:

| The query | The index |
| --- | --- |
| Its `where` shows, in one of the ways above, that the member is there | The usual one, as `index(shop_id, published_at desc, id desc)` declares it |
| Any other, `ascending` or `descending`, also where no row without the value passes | One of your own migration, with `(published_at ASC NULLS FIRST)` or `(published_at DESC NULLS LAST)`, each of which also serves the other direction |

Neither index serves the other query. Where the rows without a value are not wanted, or are left out in a way that is not judged, write
`is not null` in the `where`.

### Text

The order of texts is the database's: Goodb writes no `COLLATE`, for `order by` as for `<`, `<=`, `>` and `>=` between texts.
PostgreSQL follows the collation of the database; SQLite compares bytes, so capital letters come before small ones and accented
letters come last. With the words `ana`, `Bruno` and `Álvaro`:

<!-- example:goql
entity Word {
  id: Int @primary;
  text: String;
}
-->
```goql
query words_in_order() { from w in Word order by w.text select { w.text } }

mutation remove_words_below(bound: String) { delete Word w where w.text < bound }
```

| | PostgreSQL (`en_US.utf8`) | SQLite |
| --- | --- | --- |
| `words_in_order()` | `Álvaro`, `ana`, `Bruno` | `Bruno`, `ana`, `Álvaro` |
| `remove_words_below("C")` removes | all three | `Bruno` |

So the collation also decides which rows a range filter of an `update` or a `delete` reaches. `==` and `!=` are not affected by it
(with a deterministic collation, which PostgreSQL databases have unless one of your own says otherwise). The collation of a PostgreSQL
database depends on where it was created: the `-alpine` images, for one, order `en_US.utf8` as bytes.

## Optional Filters

A clause that depends on a parameter that may be missing says so with `when`:

<!-- example:uses user, post -->
```goql
query search_posts(status: String, author: String? = null, title: String? = null) {
  from p in Post
  where p.status == status
  where p.author.email == author when author
  where p.title == title || p.status == title when title
  select p
}
```

The clause is part of the command only when the value is not null, and then as a whole. `when` takes one `Type?` parameter, with a
default or without, or several joined by `&&`; one that cannot be missing is `ORM069`. It asks whether there is a value: `when flag`
on a `Bool?` also applies for `false`.

A `Type? = null` parameter used in a clause whose `when` does not name it is an error that shows the clause to write (`ORM061`),
unless it is on the left of `??`, in `is null`, or read [where a condition asks first](#where-a-condition-asks-first). One without that default is `ORM065` where it is compared or searched for. The SQL is
assembled from pieces fixed at build time.

### In Parentheses

`when` works the same in every query in parentheses of a query: in `any`, `all`, `count` and the other aggregates, in a `let`, and in
a collection that is selected. It covers the `where`, `skip` or `take` that it ends, and nothing around it:

<!-- example:goql
entity Customer {
  id: Uuid @primary;
  name: String;
  orders: Set<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  day: Date;
}
-->
```goql
query with_orders(since: Date? = null) {
  from c in Customer
  where any(from o in c.orders where o.day >= since when since)
  order by c.name
  select c
}
```

Without `since`, this is every customer with an order: the filter is left out, and `any` stays. To leave out the whole condition, end
the outer clause with the `when`: `where any(from o in c.orders where o.day >= since) when since`. A clause inside one that is left
out goes with it. What the inner query selects, joins or sorts by is no clause of its own `when`, so the clause around it answers for
the parameters there.

A mutation leaves no filter out, in its parentheses either.

### Where A Condition Asks First

What a condition has shown to be there is read as there: a `Type?` parameter is then compared and searched for as any other. It is for
the places that have no `when`, such as a `select`, an `order by` and a mutation, and for a parameter that decides only a part of a
condition:

<!-- example:goql
entity Item {
  id: Int @primary;
  code: String;
  maker: String;
}
-->
```goql
query by_priority(first: String?, second: String?) {
  from i in Item
  order by i.id
  select { i.id; rank = first is not null && i.code == first ? 0 : second is not null && i.maker == second ? 1 : 2 }
}

mutation forget(code: String, maker: String?) {
  delete Item i where i.code == code || (maker is not null && i.maker == maker)
}
```

| Shows that `p` is there | Where |
| --- | --- |
| `p is not null && …`, `p is null \|\| …` | on the right, also through parentheses and a longer chain |
| `p is not null ? … : …` | in the first value |
| `p is null ? … : …` | in the second value |
| `!(p is null)` | as `p is not null` |

It holds in a query in parentheses that is written there, and ends with that part: in `(p is not null && i.code == p) || i.maker == p`
the last `p` may be missing, and is refused (`ORM065`). A `let` before the condition is read as it was written, without it. It is so for
parameters alone: a member that may be missing is compared as before. `skip` and `take` still need `when`.

Each form says something else of the rows without a value:

| | Without a value |
| --- | --- |
| `where i.code == p when p` | every row; the filter is not in the SQL |
| `where p is null \|\| i.code == p` | every row; the filter stays in the SQL |
| `where p is not null && i.code == p` | no row |

To leave a filter of a query out, write `when`: the database then plans the statement without the filter. Write `p is null || …`
where there is no `when`, as in a mutation, and `p is not null && …` where nothing may match without a value.

**In an `update` or a `delete`, `where p is null || …` alone writes or removes every row when `p` is left without a value.** Write
`p is not null && …` there, unless that is what you want.

### One Filter Or Another

Each `where` is one more condition. `or where`, right after a `where`, is another way to pass that same filter:

<!-- example:goql
entity Product {
  id: Uuid @primary;
  tenant_id: Uuid;
  name: String;
  code: String;
}
-->
```goql
query search_products(tenant: Uuid, name: String? = null, code: String? = null) {
  from p in Product
  where p.tenant_id == tenant
  where p.name == name when name
  or where p.code == code when code
  order by p.id
  select p
}
```

| Given | Condition |
| --- | --- |
| `name` and `code` | `tenant_id = … AND (name = … OR code = …)` |
| `name` alone | `tenant_id = … AND name = …` |
| neither | `tenant_id = …` |

- A `where` and the `or where`s right after it are one group, and a row has to meet one of those that are on. The next `where`
  begins another group. Groups are joined by AND, so an `or where` never lets through what another `where` keeps out, nor the
  condition of a `join` or a policy.
- With nothing given the group is no condition, and **every row that the rest lets through is read**. When a search with no filter
  should find nothing, ask for it before the call.
- `when` covers the whole clause that it ends: in `where a || b when x`, both.
- Another clause between the two, or no `where` before it, is a syntax error (`ORM001`).
- A group in which no clause has a `when` is `ORM698`, which shows the same filter with `||`.
- `update` and `delete` have no `or where`, since none of their filters is left out: write `||`.
- There is no `and where`, which is what a second `where` says. `or` is a word only before `where`, and may name a parameter or a
  member.

## Paging

<!-- example:uses user -->
```goql
query user_page(offset: Int, size: Int) {
  from u in User
  order by u.email
  skip offset
  take size
  select u
}
```

`skip` and `take` accept an integer literal or parameter, and may take a `when` like `where` does. A negative literal is a build error
(`ORM068`), also as the default of the parameter; a negative argument throws `ArgumentOutOfRangeException`. Without `order by` the page is not deterministic (`ORM067`,
a warning).

In a result with collections or queries in parentheses, the page counts root rows and is chosen before the children are read, so
only the children of the page's rows are read.

To fetch a page of rows together with the total count in one statement and one snapshot of the database, omit `from` and select
both in one object:

<!-- example:uses order -->
```goql
query order_page(customer: Uuid, offset: Int, size: Int) {
  select {
    items = (
      from o in Order
      where o.customer.id == customer
      order by o.day descending
      skip offset
      take size
      select o { id; total }
    )
    total = count(from o in Order where o.customer.id == customer)
  }
}
```

The method returns `ValueTask<OrderPageResult>` (see [Several Results Without `from`](shapes-joins-and-subqueries.md#several-results-without-from)).

### The Page After A Row (`after`)

`skip` reads the rows that it passes over, and a row that is added or deleted meanwhile moves the pages. Write `after` beside each key of
the `order by` to begin after the last row of the page before, whose values the caller passes back:

<!-- example:goql
entity Member {
  id: Uuid @primary
  name: String
  created_at: DateTime

  rules { index(created_at desc, id desc) }
}
-->
```goql
query members_page(at: DateTime?, last: Uuid?) {
  from m in Member
  order by m.created_at descending after at,
           m.id descending after last
           when at && last
  take 20
  select m { id; name; created_at }
}
```

`after` stands after the direction of its key and means later in this order, whichever the direction. The values are one position:

```sql
… WHERE ("created_at", "id") < ($1, $2) ORDER BY "created_at" DESC, "id" DESC LIMIT 20
```

Keys of different directions work too, as in `order by m.created_at descending after at, m.id after last`, which is
`"created_at" <= $1 AND ("created_at" < $1 OR "id" > $2)`. An index that begins with the keys in these directions finds where the page
begins, and reads no row before it but those that tie with the position in the first key, where directions differ, and also on SQLite
where the first key is a `Decimal` or is computed, or the second one is the `Int` or `Long` primary key. No row with that position has to be there still.

- **The first page** has no position: the one `when` after the last key leaves all of it out, and keeps the order. A `Type?` parameter needs it.
- **Every key has its `after`, or none has**, and the keys tell any two rows apart: end them with the primary key, or with a `unique`
  whose members are there. A member that the `where` compares with one value counts too. Where a `join` repeats a row, the other row
  needs its key as well.
- **A key that may be missing** is refused, unless a `where` shows that it is there, as `where m.seen_at is not null` does, also one before a
  `take` or a `pick` that the `order by` follows. A computed key is there where the `where` tests or compares that same expression, as
  `where length(m.nick) is not null` for `order by length(m.nick)`. Where `is not null` does not take the expression, as `m.rate * 2.0`, or
  it reads other rows, as `max(…)`, name it: `let key = …`, `where key is not null`, `order by key after …`.
- **The value** is a parameter of the type of the key, or a `let` before the `from`. A reference is no key here: write its parts, as
  `m.team.id after team`.
- **Beside other clauses**: `skip` is refused, and so is `after` once there is a `group`: page the rows first, in a query that is the source, as
  `from m in (from m in Member order by … after … take 20 select { m.team_size }) group …`. A `pick` goes before the `order by` with `after`. Row locks and
  `select distinct` are taken. The rows of a query in parentheses can have a position of their own.

What a position lacks is `ORM712`. `update` and `delete` have no pages (`ORM650`).

A caller who keeps the key alone can have the query read the rest. The value of a `let` may not be missing, so `??` says where the
page begins when there is no such row. It is computed once, and in a query in parentheses once for each row around it, but where there is no
place for that: after a `group`, in the `on` of a `join`, in a clause with a `when`, or in a branch that may be skipped, the statement may
have it twice.

<!-- example:goql
entity Member {
  id: Uuid @primary
  name: String
  created_at: DateTime
}
-->
```goql
query members_after(last: Uuid) {
  let at = max(from m in Member where m.id == last select m.created_at) ?? now()

  from m in Member
  order by m.created_at descending after at, m.id descending after last
  take 20
  select m { id; name; created_at }
}
```

## The First Rows Of Each Key

`take` cuts the result; `pick` chooses rows of each key. `pick n per key` keeps, of the rows of each key, the first `n` in the
order of the `order by` before it. Here, the last order of each customer:

<!-- example:uses order -->
```goql
query last_orders() {
  from o in Order
  order by o.day descending, o.id
  pick 1 per o.customer
  select o
}
```

- `n` is an integer literal or parameter, as in `take`. There may be several keys: `pick 2 per o.customer, o.day`.
- An `order by` before it is required (`ORM667`). Rows that tie in it have no order between them, so end it with a key, as `o.id`
  above; otherwise which of them is kept may change from one run to the next.
- A key is what a key of [`group`](shapes-joins-and-subqueries.md#grouping) is: a reference stands for its key, the rows where it is
  missing are those of one key, and a type that cannot be compared is refused (`ORM679`). It may be computed, and needs no name.
- The rows come in the order of that `order by`. What is written after `pick` holds for the chosen rows: another `order by`, a
  `skip` or `take`, and a `where`. As after a page, a `select distinct` of something else than what orders them needs an
  `order by` of its own, on what it selects.

So the place of a `where` matters. Before `pick` it chooses the candidates, and after it, among the chosen. This gives the
customers whose *last* order is a large one; with the `where` first, it would give the last large order of each customer:

<!-- example:uses order -->
```goql
query large_last_orders(least: Decimal, size: Int) {
  from o in Order
  order by o.day descending, o.id
  pick 1 per o.customer
  where o.total >= least
  take size
  select o { id; total }
}
```

`pick` works in a `stream query`, in a query in parentheses, where the rows are those of the owner, in the argument of an aggregate,
and after a `group`. It takes no `when`, and is refused with a row lock (`ORM491`) and in an `update` or a `delete` (`ORM650`).

It is one statement, with `row_number()`, on both databases. The database reads every candidate, so filter before `pick` what you
can; an index on the keys followed by the order spares it a sort.

## Views

A `view` is a query that the database keeps, and that other queries read as they read an entity. Its members are those of its
`select`, with their types:

<!-- example:uses order -->
```goql
view LargeOrder {
  from o in Order
  where o.total >= 1000
  select { o.id; o.customer; o.total }
}

query large_orders(least: Decimal) {
  from o in LargeOrder where o.total >= least select o
}
```

- It is a declaration of the schema, beside `entity`: `PascalCase`, and with `@table("…")` before it for another name in the
  database.
- Its query takes no parameters and no value of the session, and no `into`. Each thing that it selects has a name, and is a value or
  a reference: no nested object, no collection. An `order by` needs a `take` or a `pick` after it. What breaks a rule is `ORM688`.
- A view may read other views, of other modules too, and never itself.
- A [`let` before its `from`](shapes-joins-and-subqueries.md#let) is one value for all its rows. One that calls no function of the
  database, or [`@pure`](custom-types-and-database-features.md#a-pure-function) ones alone, is written in each place that reads it, also when it reads rows: PostgreSQL then merges
  the view into the query that reads it, and two places may compute it twice. One that calls another function is computed once for each place of a statement that
  reads the view, and again in the next statement. PostgreSQL does not merge such a view, so a join for a few rows reads all the
  rows of the view.
- It has no key and no table. It is not written to, and no member of an entity refers to it (`ORM689`).
- On PostgreSQL every view is made `WITH (security_invoker = true)`, so the policies of the tables under it hold for who reads. Such
  a unit needs the values of the session that it would need over the tables, and the role needs `SELECT` on the view and on what the
  view reads. It takes PostgreSQL 15: an older server is refused before anything is made (`ORM690`).
- A view that something else makes is an [`external view`](custom-types-and-database-features.md#external-views). So is one that only SQL can
  write, as one over a function of the project that gives many rows: [three migrations](migrations.md#external-views) make the
  table, then the function and the view, and then declare it.
- `EnsureCreated` makes the views after the tables. [Migrations](migrations.md#views) make them, and make them again when a table
  that they read changes.

### Views That Keep Their Rows (`@materialized`)

A view runs its query each time that it is read. With `@materialized` PostgreSQL keeps the rows, so that a query that costs much
runs once, and shows them until a mutation says [`refresh`](mutations.md#refreshing-a-materialized-view):

<!-- example:uses order -->
```goql
@materialized
view CustomerTotal {
  from o in Order
  group o by o.customer into g
  select { g.customer; total = sum(from o in g select o.total) }

  rules {
    primary(customer)
    index(total desc)
  }
}

query best_customers() {
  from c in CustomerTotal order by c.total descending take 10 select c
}

mutation refresh_customer_totals() {
  refresh CustomerTotal concurrently
}
```

- **On SQLite it is a plain view**, whose rows are always the present ones, and `refresh` sends nothing. A program that needs the
  former rows does not find them there: do not read one to know how things were.
- `rules` comes after the query, and takes `primary`, `unique` and `index` over the members of the view. They call no function: give
  the call a name in the `select`, and index that member. They are indexes of
  PostgreSQL, and SQLite gets none. A `primary` gives no key type and no `GetAsync`: read the view with a query. Two rows with one key
  make the migration or the `refresh` fail.
- **It has no policies.** What it keeps is what its owner read, and who may read the view reads all of it. So one that reads an entity
  with a policy is refused, through other views too (`ORM688`), and the database is asked for row level security that the schema does not say before the view is
  made, at the end of every migration, and when `EnsureCreated` finds the view there (`ORM699`).
- It takes no `now()`, which would be the time of the last `refresh`.
- A `let` before its `from` that calls a function of the database has the value of the last `refresh`. On SQLite it is another one
  in each statement.
- It is made with its rows, which takes as long as its query does.

## One Row At Most (`select one`)

`select one` gives the row or `null`, in place of a list. `user_by_email` at the top of this page returns `ValueTask<User?>`:

```csharp
User? user = await session.UserByEmail("ada@example.com");

var known = await session.UserByEmail("ada@example.com") ?? throw new UserNotFoundException("ada@example.com");
```

`one` means **at most one**, and the build proves it: nothing fails at run time, and no second row is left out in silence. There is
a proof where

- the condition says that every member of the primary key, or of a `unique`, is equal to a value that is not of the same row: a
  parameter, a literal, a value of the session or a `let` before `from`. A reference counts by its key (`b.author == author`). A
  `unique(…, where: …)` counts where the query has its condition too; or
- there is a `take 1`, written as a number. With `order by` it is the first row: `order by o.day descending take 1`.

A condition under `when` or `||`, an `in`, a `take` of a parameter, and a `join` that may meet several rows for one prove nothing. Nor
does the key of a `group`, of a `view` or of `from e in (…)`: there only `take 1` does. What a policy hides proves nothing
either, so a `unique(tenant_id, email)` needs `u.tenant_id == session.tenant_id` in the condition. Without a proof the build says so at the
`one` (`ORM707`), with what to write: `@unique` on the member, `order by … take 1`, or no `one`.

- The result is never one row without the word, also by a key. So a `@unique` added somewhere else changes no method and no JSON.
- The SQL is the same with the word and without it.
- `select one u.name` gives one value. Of an optional member it is `ORM150`, because `null` would not say whether the row was there:
  write `select one { u.nickname }`.
- A `stream query`, a query without `from`, and the query of a `view` take no `one` (`ORM708`).
- `one` is a word only there. A row, a parameter or a `let` may be named `one`, but not where `select one` would also mean it
  (`ORM709`).

A [query in parentheses](shapes-joins-and-subqueries.md#queries-in-parentheses) in a `select` takes it too, and gives an object or a
value that may be missing in place of a list:

<!-- example:define customer_orders_of_one goql
entity Customer {
  id: Uuid @primary;
  orders: Bag<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  total: Decimal;
  day: Date;
}
-->

<!-- example:uses customer_orders_of_one -->
```goql
query customers_with_last_order() {
  from c in Customer
  order by c.id
  select {
    c.id
    last = (from o in c.orders order by o.day descending take 1 select one { o.id; o.total })
  }
}
```

## Lists And Explicit Streams (`stream query`)

A `query` with `from` and no `one` returns `ValueTask<IReadOnlyList<T>>`: it runs as soon as it is called, reads every row before returning
without boxing or copying the list, gives an empty list (never `null`) when no row matches, and releases the reader immediately
so the next command of a transaction can run right away. A failure at any row fails the call.

```csharp
IReadOnlyList<Order> orders = await session.CheapestOfTheBiggest();
```

When you want to stream rows one by one — for a large export or early exit — declare `stream query` (at module level or inside
a `group`):

<!-- example:goql
entity Book {
  id: Int @primary;
  title: String;
}
-->
```goql
stream query all_books() {
  from b in Book order by b.id select b
}
```

A `stream query` returns `IAsyncEnumerable<T>`: nothing is sent until it is enumerated, each enumeration sends it again, and
while open it holds the connection until the last row or disposal. `stream` is a keyword only before `query` (members,
parameters, aliases, groups, and units may still be named `stream`). Writing `stream` before a query without `from` or before
a `mutation` is `ORM584`.

**A stream gives one row of the main `from` at a time, with all of its collections.** A collection is not streamed: it comes
inside its row, whole (on PostgreSQL as one typed array for each column, on SQLite as one JSON text). Many posts with few
comments each stream well. One post with a million comments does not: the comments come together, and are in memory together.

For a collection that may be large, stream from its own entity:

<!-- example:goql
entity Post {
  id: Uuid @primary;
}

entity Comment {
  id: Int @primary;
  post: Post;
  number: Int;
  text: String;

  rules {
    index(post, number);
  }
}
-->
```goql
stream query comments_of(post: Uuid) {
  from c in Comment
  where c.post.id == post
  order by c.number
  select c { number; text }
}
```

An `order by` that no index serves makes the database sort everything before it gives the first row. Here, an
`index(post, number)` on `Comment` serves the filter and the order.

`session.QueryAsync(...)` (raw SQL written in C#) stays a stream (`IAsyncEnumerable<T>`). From .NET 10 on, `System.Linq` has
`SingleOrDefaultAsync()`, `FirstOrDefaultAsync()`, `AnyAsync()` and `ToListAsync()` for async streams with no extra package.

A query without `from` always produces one row and returns `ValueTask<T>` directly:

```csharp
var page = await session.OrdersPage(customerId, offset: 0);
var count = await session.OrderCount(customerId);
```

### Is there one?

To ask only whether a matching row exists without reading any row back, write a query without `from` using `any(…)`:

<!-- example:uses order -->
```goql
query has_open_order(customer: Uuid) {
  select any(from o in Order where o.customer.id == customer && o.open)
}
```

```csharp
bool open = await session.HasOpenOrder(customerId);
```
