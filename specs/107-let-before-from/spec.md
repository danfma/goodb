# Feature 107: a `let` before `from` is a value of the whole query

The place of a `let` says how often it is computed (#319). After `from` it is inside the loop, once for each row, as in a
`foreach` ([103](../103-functions-in-goodbql/spec.md)). Before `from` it is outside, one value for the whole query.

```goql
query share_of_each(day: Date) {
  let batch = new_id()
  let total = sum(from s in Sale where s.day == day select s.amount)
  from s in Sale
  where s.day == day
  select { s.id; batch; share = s.amount / total; total }
}
```

```sql
WITH "batch" AS MATERIALIZED (SELECT gen_random_uuid() AS "v"),
     "total" AS MATERIALIZED (SELECT (SELECT COALESCE(sum(s.amount), 0) FROM sale s WHERE s.day = $1) AS "v")
SELECT s.id, (SELECT "v" FROM "batch"), s.amount / (SELECT "v" FROM "total"), (SELECT "v" FROM "total")
FROM sale s WHERE s.day = $1
```

SQLite takes the same form. The examples have the syntax of [105](../105-one-syntax/spec.md).

## Decided

1. **A named query that calls a function of the database has its rows computed once**, where it is read more than once
   (FR-032). `let rows = (from s in Sale select { s.id; tag = new_id() })` is written today at each place that reads it, so
   each place gets other tags. A name that was given a value has that same value wherever it is read later. The rows are
   held, so a filter by the key outside of the query reads all of them: a slower query is the choice of who writes it, while
   a wrong value is seen by nobody.
2. **A `view` may have a `let` before `from`**, and so may a query in parentheses in it. A value that calls no function of
   the database is written in its place there, also when it reads rows, so that PostgreSQL still merges the view into the
   query that reads it. One that calls a function is held, and that view is not merged (FR-040 to FR-044).
3. **"Calls a function of the database" means one that is not `@pure`** ([111](../111-pure-functions/spec.md)), on all of this
   page but FR-010, FR-030 and FR-031. What these hold before the main `from` is held so that it is computed once, whatever
   the function is.

## What may stand there

- **FR-001**: One value: a parameter, `session.x`, a literal, `now()`, a function, an aggregate over a query of its own, what a
  `let` before it names, and an expression of these. Its type is the one that it has after `from`.
- **FR-002**: Or a query in parentheses, which is a name for its rows, as today ([098](../098-combined-queries/spec.md)).
  FR-032 says when its rows are computed once.
- **FR-003**: What follows `=` tells them apart, for the reader and for the build. **A query in parentheses is always
  rows**, also with `take 1`. **Everything else is one value.** Where rows are read as a value, `s.day == r`, it stays
  `ORM143`, and the message adds the way to have one: `max(from s in Sale select s.day)`.
- **FR-004**: No row is there. `let x = s.amount` before `from s` is an error at `s`: `s` is a row of the `from` below; write
  this `let` after it. The same for a collection of the row, `c.orders`.
- **FR-005**: The value is read in every clause and in the result: in a query in parentheses, in the queries of `also`, in the
  aggregates, and after `group … into g`, a page or a `pick`. `ORM617` is about names of the rows, and this is none. `skip` and
  `take` read a parameter or a number, as today.

## How often

- **FR-010**: A value that calls a function of the database is computed at most once for the query, and is the same wherever
  it is read. It is not computed when no row asks for it, when the clause with `when` that reads it is left out, or when
  nothing reads the `let`, which is then checked and not in the SQL, as after `from`.
- **FR-011**: An aggregate over no rows gives what it gives elsewhere: `count` and `sum` are 0, `any` is false, `all` is true,
  and `average`, `min` and `max` are missing, so their type has `?`. A comparison with a missing value keeps no row.
- **FR-012**: **In parentheses.** `(let v = new_id() from o in c.orders …)` is outside of its own loop and inside the loop of
  `c`: one value for each `c`, whether the query reads `c` or not. The same in an aggregate, `count(let v = … from …)`.
- **FR-013**: The loops are those around the place where the `let` is **written**. A query that is the source of the main
  `from`, or that a `let` before it names, is in no loop: its value is one for the statement, wherever the name is read.
- **FR-014**: A function in such a `let` is computed in the loop around it, as if that query had the `let` before the
  clause. Where 103 has no place for that, it is refused: in a mutation, after a `group`, in the `on` of a `join`, in a key
  of a `group` or of a `pick`, in a clause with `when`, and in a part that may be skipped. The message says to name it after
  the outer `from`, or to pass it as a parameter. A value that calls none is written in place there, since it is the same
  each time.
- **FR-015**: A `let` **after** an inner `from` is once for each row of both loops. This belongs to 103, which ties such a
  `let` to the rows of every loop around it (FR-012 there). Its criterion stays here too, in SC-004.

## Names and C#

- **FR-020**: The name of a parameter, of a row or of another `let` is refused (`ORM064`), before and after `from` alike.
  Nothing is hidden, so one name never has two meanings in a query.
- **FR-021**: Nothing new is in the signature: no parameter, no type. A `stream query` stays one statement.

## The SQL

- **FR-030**: A value that calls no function of the database, reads no rows and computes nothing from a held value (FR-035) is
  **written in its place**. It has to be:
  SQLite gives `now()` in a `WITH` the time of its first read, 51 ms later than the `now()` of the same statement in a test
  with a slow reader. In its place it was the same everywhere. A `now()` inside of what is held in a `WITH` keeps that later
  time on SQLite, and the guide says so.
- **FR-031**: Any other value of a query is a materialized `WITH` at the start of the statement, read as
  `(SELECT "v" FROM "batch")`, however often it is read. Those of a source are there too, and never inside the source. One that
  belongs to a loop around it (FR-012) has the SQL of a `let` after the outer `from`. A view is another case (FR-041).
- **FR-032**: **A named query** that calls a function of the database and is read more than once is a materialized `WITH` of
  its rows, on both databases. More than once is two or more places of the SQL, where a name that is itself written in two
  places counts twice, or one place that runs again for each row of a loop which the `let` is outside of, the source of a
  `join` included. Any other named query, one that calls no function or one that is read once, is written where it is read,
  with the SQL of today.

  ```goql
  query tagged() {
    let rows = (from s in Sale select { s.id; tag = new_id() })
    from a in rows
    join b in rows on b.id == a.id
    select { a.id; a.tag; again = b.tag }
  }
  ```

  ```sql
  WITH "rows" AS MATERIALIZED (SELECT s.id, gen_random_uuid() AS "tag" FROM sale s)
  SELECT a.id, a.tag, b.tag FROM "rows" a JOIN "rows" b ON b.id = a.id
  ```

- **FR-033**: **In a loop**, which is that of FR-012 and FR-013, such a query has its rows once for each row of the loops
  around it, whether it reads that row or not. So it is too where the `let` stands after the outer `from`. A `WITH` inside
  the parentheses does not do it: SQLite computed it once for each place. The outer rows, as they are at the `let`, are held
  first, and then the rows of the query with the key of the outer row beside them. Each place reads those of its key:

  ```sql
  WITH "outer" AS MATERIALIZED (SELECT c.id FROM customer c),
       "rows" AS MATERIALIZED (SELECT "outer".id AS "k", o.id, gen_random_uuid() AS "tag"
                               FROM "outer" JOIN "order" o ON o.customer_id = "outer".id)
  SELECT … FROM "outer" … (SELECT … FROM "rows" WHERE "rows"."k" = "outer".id) …
  ```

  What the query says of all its rows, as `take`, `distinct` or a `group`, it says of those of one outer row: by a `LATERAL`
  on PostgreSQL, and by the key on SQLite, as `pick` does. Where a function has no place in the loop around it (FR-014),
  such a query has none either, and is `ORM703`, with the function and the places that read the name. The message says to
  name the query before the main `from`, where it reads nothing of the row, or to read it once.
- **FR-034**: The guide says what FR-032 costs. A filter by the key that stands outside of the named query reads all the
  rows of the query, and no index. So the filter belongs inside the parentheses.
- **FR-035**: **What is computed from a held value is held too** (#406), as `begins` of `let tz = max(…); let begins =
  datetime(day, "00:00", tz)`, and `next` of `let next = total + 1`. Under a policy PostgreSQL may run nothing that is computed from a
  held value before the policy, so a filter by it read every row of the tenant; a held value that is read as it is, is a limit of the
  index. The rule asks what the value reads, and not which function it calls.
  - The name of a held value, alone or in parentheses, computes nothing and is that value. A literal, a parameter and what is computed of
    parameters, the session and `now()` stay in their place (the table below).
  - In parentheses inside a loop it is held for the statement where it reads no row and calls no function. Under a `when` it is not, since
    its parameters may not be sent. One that calls a function there follows FR-012 and FR-014, `@pure` or not.
  - A view writes it in its place (FR-040).
  - On SQLite a value that reads `now()`, and neither reads rows nor calls a function, stays in its place, for the reason of FR-030. So
    does what is computed from it.

| Tried, for one value | PostgreSQL 17.12 | SQLite 3.54.1 |
| --- | --- | --- |
| `WITH` read as a subquery: `select`, `where`, `order by`, nested, `UNION ALL`, page | 1 call, 1 value | 1 call, 1 value |
| The same, `s.tag = v`, 200,000 rows | Index, also with a generic plan | Index |
| `CROSS JOIN` after the table | Index, but refused after `GROUP BY` | **Every row is read**: 36 ms and not 0.4 |
| `(SELECT f())` in each place | A value for each place | A value for each place |
| `f()` in each place | A call for each row, no index: 217 ms and not 1.4 | Index; a call for each place, or for each row |

| Case | Result, on both unless it says |
| --- | --- |
| `total` read in `where` and in `select` | One sum. Written in place there are two: 1,650 pages and not 1,100 on PostgreSQL |
| `total` after `from`, as today | The same values. SQLite copies all 200,000 rows first: 57 ms and not 3.2 |
| `day + 364` in place, `s.day >=` it | Index, generic or not. PostgreSQL, when it plans for the value, expects 544 rows and 547 come. In a `WITH` it expects 66,667 |
| `sum`, `count`, `max` of no rows | 0, 0, null. `s.amount > max` keeps no row |
| Never read; no row comes; a side that is not taken | No call. A `let` that reads another one: each called once |
| After a `group`: the share of each day, `having` too | The shares add up to 1 |
| A row lock that waited for another transaction | PostgreSQL: each function called once |
| In parentheses, a `WITH` inside, 10 outer rows | **1 value for all 10**, whether it reads the outer row or not |
| The same, tied to the outer key | PostgreSQL: 10 values, 10 calls. SQLite: **5 values inside one row**, 200 calls |
| The same, computed in the loop around it (FR-012) | 10 values, 10 calls, whether it reads the outer row or not |
| A named query with a tag for each row, read in two places: written in each; in a `WITH` | 0 of 5 rows had the same tag; 5 of 5 |
| The same, read in one place inside a loop of 3 rows: written there; in a `WITH` | Other tags for each of the 3; the same for all |
| The same, one filter by the key outside of it, 200,000 rows: written there; in a `WITH` | 1 row read; 200,000 |
| A named query in a loop, held with the outer key (FR-033), read in two places, with `take` too | Each outer row has tags of its own, the same in both places |

So nothing is held inside the parentheses. The condition `("c"."id" IS NULL OR TRUE)` of 103 ties a `LATERAL`; in a `WITH`,
PostgreSQL removed it and gave one value. The row "tied" had the key as a column.

**Under a policy** (#406), forced, for a role that is not the owner: 20,000 rows of one tenant, `index(studio, starts)` and a filter by the
studio and by two instants that keeps 24 rows. PostgreSQL 16, 17 and 18 gave the same plans. Custom and generic plans were the same but
where it says.

| The limits are | With the policy | Without |
| --- | --- | --- |
| `datetime(day, "00:00", tz)` in place, `tz` held | Filter: the 10,000 rows of the studio, 615 to 768 ms | Index, 0.2 ms |
| The same, each held | **Index, both limits**, 0.3 ms | Index, 0.3 ms |
| `datetime(day, "00:00", zone)` of parameters, in place | Index, 0.1 ms | Index, 0.1 ms |
| The same, each held | Index, 0.1 ms | Index, 0.1 ms |
| Of parameters, with `? :`, a sum, a regular expression or `now()`, in place | Index | |
| Of parameters, with `??`, in place | Index; **a forced generic plan filters**. By itself PostgreSQL chose none in 12 runs | |
| `datetime(day, "00:00", r.studio.tz)`, of the row that is joined | Filter, 490 to 590 ms | Index, 0.2 ms |
| The same, computed in a `LATERAL` of the studio | Index, 0.2 ms | Index, 0.2 ms |

So what is computed of parameters alone is not held: it would gain nothing, and lose the estimate of a plan that knows the value.
With no filter by the studio, PostgreSQL 16 and 17 read the table by order for the held limits also without a policy, 1.7 ms and not 1.1:
the index does not begin with the instant. PostgreSQL 18 searches it.

On SQLite the two forms have the same search. Where 20,000 rows show the value, its function is called once and not 20,000 times.

## In a view

A `view` ([099](../099-views/spec.md)) has the `let` before `from` of a query, and its SQL is that of the same query (FR-001
there), but for a value that reads rows and calls no function: FR-040 takes the place of FR-031.

```goql
view ShareOfSale {
  let total = sum(from s in Sale select s.amount)
  from s in Sale
  select { s.id; share = s.amount / total; total }
}
```

```sql
CREATE VIEW "share_of_sale" ("id", "share", "total") WITH (security_invoker = true) AS
SELECT s.id, s.amount / (SELECT COALESCE(sum(s.amount), 0) FROM sale s), (SELECT COALESCE(sum(s.amount), 0) FROM sale s)
FROM sale s
```

- **FR-040**: A value that calls no function of the database is **written in each place**, on both databases, also when it
  reads rows. PostgreSQL then merges the view into the query that reads it. In one statement every place gives the same
  value. Two places may compute it twice, and the guide says so.
- **FR-041**: A value that calls a function of the database is a materialized `WITH` in the view. It is one value for each
  place of a statement that reads the view, and a new one at each statement. PostgreSQL does not merge such a view: a join
  for a few rows reads all the rows of the view. The guide says both.
- **FR-042**: In a `@materialized view` such a value is computed at each `refresh`, and stands still until the next. SQLite
  has a plain view there (099), so it is new at each statement.
- **FR-043**: A query in parentheses in a view may have a `let` before its `from` too. A value there that calls no function
  follows FR-040, and one that calls a function FR-012 and FR-014. A named query in a view follows FR-032 and FR-033.
- **FR-044**: What a view refuses stays refused in such a `let`, with the message of today: a parameter, a session value, a
  function with a body (103), and `now()` where the view is materialized. What the `let` reads counts as read by the view,
  for the policies, for the refusal of `@materialized` and for the order of creation. A `let` is part of the text of the
  view, so one that changes is an `alter view`. An `external view` has no query, and so no `let`.

| Case, on PostgreSQL 17 unless it says | Result |
| --- | --- |
| A join for 200 rows over a view of 200,000, with a value that reads rows as a subquery in its place | 1,401 rows read |
| The same, with that value in a `WITH` of the view | 200,000 rows read |
| A view with a function in a `WITH`, read in one place of a statement, on both | 1 call and 1 value; another at the next statement |
| The same view, read in two places of one statement, one of them inside a loop, on both | 2 calls, a value for each place |

## What proves it

- **SC-001**: `batch` is one value in 1,000 rows, equal in `select`, in `where` and in a nested query, and a function that
  counts its calls says 1. On both databases, with a costly function too.
- **SC-002**: `where s.tag == batch` over 200,000 rows uses the index on both, and on PostgreSQL also with
  `force_generic_plan`.
- **SC-003**: `total`, read in `where` and in `select`, is one aggregate in the plan. Of no rows it gives what FR-011 says.
- **SC-004**: In parentheses, 10 outer rows have 10 values, each the same inside its row: where the query reads the outer
  row, where it does not, and where the outer rows are of a `join`. For FR-015, which 103 brings, 50 rows of two loops have
  50 values.
- **SC-005**: A value that is not read, and one that only a clause with `when` left out reads, are not called.
- **SC-006**: `share = sum(g.each.amount) / total` after a `group` builds and adds up to 1.
- **SC-007**: Every message of FR-003, FR-004, FR-014, FR-033 and FR-044 has a test of its place and its text, and FR-014
  one for each place.
- **SC-008**: The SQL of every query that builds today is the same, except the named queries of FR-032 and FR-033, and what 103
  changes for FR-015.
- **SC-009**: The rows of a named query with a tag have the same tags in two places, in one place inside a loop and in a query
  without `from`, on both databases. A function that counts its calls says one for each row.
- **SC-010**: In a loop, each outer row has tags of its own, the same in both places: where the named query reads the outer
  row, where it does not, and with a `take`.
- **SC-011**: On PostgreSQL, a join for 200 rows over a view of 200,000, with a `let` that reads rows, finds the 200 by the
  index and has no `CTE Scan`. The two places of such a value give the same, on both databases.
- **SC-012**: A view with a function in a `let` gives one value for all the rows of a place, and another at the next
  statement, on both databases.
- **SC-013**: On PostgreSQL, a `@materialized view` with a function in a `let` gives the same value until a `refresh`, and
  another after it.
- **SC-014**: A query in parentheses in a view, with a `let` before its `from`, gives what the same query gives outside of a
  view, for a value that calls a function and for one that calls none. A named query in a view has the tags of SC-009.

- **SC-015**: Under a forced policy, the plan has both limits in its `Index Cond` and reads only the rows that the filter keeps, with a
  custom and with a generic plan. On SQLite the same query searches the index by both.

## Out of scope

- **The instant of a joined row, computed once for that row** (#406). It needs a step that finds what in a filter reads one joined row
  alone, computes it beside that row before the other table is read, and keeps the order of the joins, which a `LATERAL` with `OFFSET 0`
  takes from the planner. The check of the zone alone, made once, leaves the filter outside of the index: 10 ms and not 0.2.
- **One row of a query as a value**, and a member of it. The language has no such form after `from` either.
- A `let` of a mutation: it stays a syntax error, and a parameter gives one value to all its statements. No `insert` takes its
  rows from a query today.
- A query without `from`: each `let` of one value there is one value already. Its named queries do follow FR-032.

## The order

First the values before the main `from` and the named queries, then those in parentheses, then views. FR-015
comes with 103. Each has its guide, `llms.txt`, grammars, completion (before `from`, no row is offered) and entry in
`tooling/RELEASES.md`.
