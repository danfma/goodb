# Feature 059: Row Locks in a Query

A query locks the rows that it reads, until its transaction ends. PostgreSQL only.

> [121](../121-lock-for/spec.md) changed how a lock is written and which rows it may name. What is said here of sessions, pages
> and SQLite holds.

```goql
query take_jobs(count: Int) {
  from j in Job
  where j.taken_on is null
  order by j.id
  take count
  for update skip locked
  select j
}
```

## The clause

```text
lock     := 'for' strength ('of' name (',' name)*)? wait?
strength := 'update' | 'no' 'key' 'update' | 'share' | 'key' 'share'
wait     := 'skip' 'locked' | 'nowait'
```

- **FR-001**: The clause stands after `take` (and after every `where`, `let`, `join` and `order by`) and before
  `select`. A query has one.
- **FR-002**: None of `for`, `no`, `key`, `share`, `of`, `locked` and `nowait` is reserved. Each is a word of the clause
  only inside it, so a member, a parameter, a row or a `let` may have any of these names.
- **FR-003**: Without `of`, only the rows of the entity of `from` are locked (`FOR UPDATE OF <its alias>`). Rows that
  navigations join, and collections read beside the row, are not.
- **FR-004**: `of a` locks the rows of `a` instead: the row of `from` or of a `join`. Several names are separated by
  commas. A row of a `left join` cannot be locked: PostgreSQL refuses the nullable side of an outer join.
- **FR-005**: The four strengths are those of PostgreSQL. `for no key update` lets another transaction insert a row that
  refers to the locked one, which `for update` does not.
- **FR-006**: `take` with collections chooses the page of root rows in a block of its own
  ([016](../016-predicate-expressions/spec.md) FR-021). The lock is in that block, so exactly the rows of the page are
  locked.

## Transactions

- **FR-007**: The lock needs an open transaction: outside one it ends with the statement. The generated method throws
  `InvalidOperationException` before anything is sent, for every form of result. A stream that is created in a transaction
  and read after it ended throws when it is read, also before anything is sent. The transaction may be one that the unit
  joins.
- **FR-008**: `PreparedStatement.LocksRows` marks the statement, and the session holds the rule. The transaction that a
  session over an existing connection was created with ([051](../051-existing-connection/spec.md)) counts as an open one.

## SQLite

SQLite has no row lock. Every build writes the SQL of both databases, so a build cannot know on which one a unit will run.

- **FR-009**: A unit that locks rows throws `NotSupportedException` on a SQLite session, before anything is sent, as a
  unit that calls a function without a name on SQLite does ([042](../042-functions/spec.md) FR-006). All four strengths are
  treated alike.
- **FR-010**: A project that references `Goodb.Provider.Sqlite` and not `Goodb.Provider.PostgreSql` can only run on SQLite:
  there the clause is a build error (`ORM494`). A project that references both, or neither, is not reported.
  The build sees every referenced assembly. The language server runs no MSBuild and reads the project file and the nearest
  `Directory.Build.props` and `Directory.Build.targets`. It reports `ORM494` only where the reference to the provider of
  SQLite is written plainly (`Include` and at most `Version`, in an `ItemGroup` without a condition), and nothing beside
  it could remove it or bring the provider of PostgreSQL: another project, another Goodb package that depends on it, the
  path of an assembly of Goodb (`HintPath`), a name that MSBuild computes, an `ItemDefinitionGroup`, an import, an SDK
  that is not `Microsoft.NET.Sdk…`, or one of these files that cannot be read. Otherwise it stays silent, and the build
  may still report. A package of another name that depends on the provider is not seen.

## What cannot lock

- **FR-011**: `select distinct` (`ORM491`).
- **FR-012**: An aggregate (`Any`, `All`, `Count`, `Sum`, `Average`, `Min`, `Max`) written anywhere in the query
  (`ORM491`). PostgreSQL allows some of them inside a subquery; they are refused as well until there is a use for them.
  `Count()` of a collection of values that the row holds in a column ([037](../037-value-collections/spec.md)) is no
  aggregate: it reads the row itself.
- **FR-013**: `skip` (`ORM491`): PostgreSQL also locks the rows that `OFFSET` passes over, which are none of the page, so
  the lock would hold more than the query gives. A queue needs none: `skip locked` already passes over what others hold.
- **FR-015**: A query whose rows are filtered, joined or ordered after a `take` (`ORM491`): the rows of the
  earlier page are chosen in a block of their own, and which of them would be locked is not what the query says.
- **FR-014**: A query in parentheses, and a command of a `with` or of a mutation (`ORM492`).

## Diagnostics

| Code | What |
| --- | --- |
| `ORM490` | the clause is not well formed, is written twice, or something other than `select` follows it |
| `ORM491` | the query cannot lock its rows: `distinct`, an aggregate, `skip`, clauses after a page |
| `ORM492` | a lock in a query in parentheses, in a `with` or in a mutation |
| `ORM493` | `of` names what cannot be locked: no row of `from` or `join`, a row of a `left join`, a name twice |
| `ORM494` | the project only references the SQLite provider |

## What the database does

For the guide, not rules of Goodb:

- `nowait` that fails is the `PostgresException` of the driver with `SqlState` `55P03`, and the transaction can only be
  rolled back.
- `skip locked` gives an incomplete view of the table on purpose: it is for a queue, not for a report.
- At `read committed`, a query with `order by` and a lock may return rows out of order: it sorts the rows, then waits for a
  lock and reads the row as it is then.
- Collections read beside a locked row are read as of the start of the statement, and their rows are not locked.
- PostgreSQL asks for the `UPDATE` privilege, and with row level security the rows must also pass the policies of
  `update`; the other rows are not returned. This holds for `for share` and `for key share` too.

## Out of scope

Table locks, advisory locks, locks in mutations, a lock on SQLite.
