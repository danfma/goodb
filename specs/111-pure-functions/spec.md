# Feature 111: `@pure`, a function that gives the same for the same arguments

Goodb takes every function of the database for one that may give another value at each call, as `gen_random_uuid` does. So the
rows of a named query that calls one are held, and a search by the key reads 200,000 rows and not 2. Most functions that a
project declares are not like that, and `@pure` says so (#334).

```goql
@pure
function tax(amount: Int): Int = "tax"

query taxed(id: Int) {
  let rows = (from s in Sale select { s.id; tax = tax(s.amount) })
  from a in rows
  join b in rows on b.id == a.id
  where a.id == id
  select { a.id; a.tax; again = b.tax }
}
```

Without it, `rows` is a `WITH … AS MATERIALIZED`. With it, `(SELECT s.id, tax(s.amount) AS "tax" FROM sale s)` is written at each
place that reads it. The owner decided the word, that it stands on the function, and that nothing changes without it.

## What it means

- **FR-001**: **In one statement, two calls with the same arguments give the same result, and a call changes nothing.** It says
  nothing of two statements. A function that reads a table or a setting may be `@pure`. One that writes, takes a lock, or
  reads a sequence, a random number or the running clock is not.
- **FR-002**: `STABLE` and `IMMUTABLE` of PostgreSQL are both that: `lower` is `IMMUTABLE`, `unaccent(text)` and `to_char` are
  `STABLE`. `gen_random_uuid` is `VOLATILE`, and so is **a `CREATE FUNCTION` that says nothing**. The build believes the
  annotation, as it believes the types.

## The rule

**FR-010: What Goodb holds, ties to a row or refuses only because a value may be another one the next time, it no longer does.
What it holds so that a value is computed once, it still holds.** This is for a value or a query whose functions of the
database are all `@pure`.

| Case | Today | With `@pure` |
| --- | --- | --- |
| Named query, read twice or in a loop (107, FR-032, FR-033) | Held | **Written where it is read** |
| `let` before the main `from` (107, FR-031) | Held, one call | The same, as `total`, which calls none |
| `let` before `from` in a view (107, FR-041) | Held; the view is not merged | **In each place**; it is merged |
| `let` before `from` in parentheses (107, FR-012, FR-014) | Held, or refused where that has no place | Held, or **written in place** |
| `let` after `from`, read twice (103, FR-012) | Held, tied to the keys if it names nothing of the row | Held, **not tied** |
| Argument that a body reads twice (103, FR-012) | Held by the build, or `ORM703` | **In each place**, as `a + b` |
| `with` of a mutation | One value for all its commands | The same: they are several statements |

- **FR-011**: `ORM703` stays where the value also reads rows, or calls a function that is not `@pure`. Its message, and that of
  FR-014 of 107, add: or write `@pure` before `function f`, if it gives the same for the same arguments.
- **FR-012**: The guide says that such an argument is two calls for each row, and that `let t = tax(s.amount)` makes it one.

## Where it stands

- **FR-020**: Before `function`, on the line above or on the same one, as `@materialized` before `view`, with no arguments
  (`ORM109`). This takes the place of FR-008 of [042](../042-functions/spec.md).
- **FR-021**: It holds for every name of `postgres::"…", sqlite::"…"`. One that is pure in one database alone goes without it.
- **FR-022**: Anywhere else it is `ORM036`, and a function of the language, as `lower(x)`, needs none:

  | Written | What the error says |
  | --- | --- |
  | Before a function with a body | It is as pure as what it calls: write `@pure` on the functions of the database that it calls |
  | Before a function without a type (110) | It gives nothing, so it is called for its effect: remove `@pure`, or write its type |
  | After the result or a parameter, or on any other declaration | It goes before a `function` of the database |

- **FR-023**: It opens no place where a call is refused today: a `check` and a policy stay `ORM374` (a `check` calls
  some functions of the language since [124](../124-functions-in-a-check/spec.md), and still none of the database). **It promises no index**: one
  over a function (101, 106) still needs `IMMUTABLE`, and PostgreSQL refused a `STABLE` one.

## What the database says of it

PostgreSQL judges by its own mark. Over a function that it has as `VOLATILE`, the SQL of `@pure` still finds one key by the
index, but **a join for 200 rows reads all 200,000**. And such a function that reads a table sees what others commit between
two calls: it gave 1 and then 2 in one statement. Marked `STABLE` it gave 2 and 2.

- **FR-030**: `status`, with the project and a connection, **warns** of each `@pure` function that is `VOLATILE` there. It is a
  plain warning with no `ORM` number, as that of a constraint that is `NOT VALID`: `--strict` fails for it and `--check` does
  not. It stops nothing, since most often only the mark was forgotten. It says: *'sales.tax' is declared '@pure', and the
  database has it as VOLATILE. If it changes nothing, run `ALTER FUNCTION shop.tax(integer) STABLE;` in a 'postgres::sql'
  block of a migration; else remove '@pure'.*
- **FR-031**: The line says `STABLE`, which is enough. A function that writes then fails with `INSERT is not allowed in a
  non-volatile function`. For one of PostgreSQL itself or of an extension there is no line, only: remove `@pure`.
- **FR-032**: `apply --project` ends with the same warning. Without it `apply` reads no project, as `baseline`, and says nothing.
- **FR-033**: The overload is the one of the very types (`to_regprocedure`), else those of the name that take so many arguments.
  Where their marks differ, the warning says that it cannot tell, and to declare the types that the function has. A name
  without a schema is looked for in the `search_path` of the connection, as today, and the line has the schema found. A
  function that is not there is told as missing, as today, and nothing is said of its mark.
- **FR-034**: **SQLite** is not asked, since the program registers the functions on its own connections. The guide says to
  register a `@pure` one with `isDeterministic: true`, and any other without it. A `@pure` one without it gives the same
  results with more calls. With it SQLite also takes it in an index, where one that reads a table or a setting must not be.

## Migrations and editors

- **FR-040**: `@pure` is part of the declaration in a `.goml`: `create @pure function tax(amount: Int): Int = "tax"`, and `alter`,
  which states it whole. Files keep the functions of defaults and indexes, and will keep those of views (#311), whose SQL
  depends on it. Where a file has the function, `create` writes an `alter` when `@pure` comes or goes. It runs nothing for a
  default or an index, and a view whose SQL it changes is made again.
- **FR-041**: Completion offers it, hover shows it, and the grammars of `.goql` and `.goml` take it before `function`. `pure` is
  no reserved word. The guides, `llms.txt` and `tooling/RELEASES.md` follow. Each row of FR-010 comes with its feature.

## What was run

Over 200,000 rows, on PostgreSQL 17.11 and SQLite 3.54.1. `IMMUTABLE` had the plans of `STABLE`.

| Case | `VOLATILE` | `STABLE` | SQLite |
| --- | --- | --- | --- |
| One key of a named query: held; in place | All rows, 94 ms; index | All rows, 96 ms; index | All rows, 54 ms; index |
| Named query in place, joined to 200 rows | **All rows, 78 ms** | Index, 1 ms | Index |
| `where s.tag == f(50)`: held; in place | Index; **no index** | Index; index | Index; index |
| `select f(50)`: held; in place | 1 call; 200,000 | 1 call; 200,000 | 1 call; 1, or 200,000 if not deterministic |
| View joined to 200 rows, its value held; in place | All rows; all rows | All rows, 12 ms; **index, 1 ms** | Index; index |
| `let` of nothing of the row: tied; not tied | Not run; 1 call | 200,000 calls; 1 | Not run |

## What proves it

- **SC-001**: Without `@pure` the SQL of every unit is the same, byte by byte.
- **SC-002**: Each row of FR-010 has a test of its SQL, and one that gives the same rows with `@pure` and without, on both databases.
  A join of 200 rows over a named query, and over a view, reads 200 rows there, with a `STABLE` function.
- **SC-003**: Each place of `ORM703` takes a `@pure` argument, and refuses one that also calls `new_id()`.
- **SC-004**: The line of `status`, once run, ends the warning: for a plain `CREATE FUNCTION`, an overload, a quoted name and one
  without a schema. `unaccent` and `lower` have no warning, and `gen_random_uuid` has one with no line.
- **SC-005**: Each row of FR-022 has a test. A `.goml` with `@pure` is replayed, and `create` then writes nothing.

## Out of scope

A second word for `IMMUTABLE`, a list of names known as `VOLATILE`, and results kept between statements.
