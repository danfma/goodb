# SQL And Dialects

For who changes the SQL of a query or of a command. Why the parts are these ones is in
[the design decisions](../docs/contributing/design-decisions.md) and [the architecture](../docs/contributing/architecture.md).

## The tree and its renderers

- Everything lowers to the tree of `src/Goodb.Language/Ir/SqlIr.cs`, which says nothing of a dialect. A word of
  PostgreSQL or of SQLite is written only in `PostgreSqlRenderer` and `SqliteRenderer`, over `SqlDialectRendererBase`, in
  `src/Goodb.Language/Ir/Dialects` (`DialectBoundaryTests` looks for it elsewhere).
- A new `SqlExpr` needs an arm in `SqlRewriter`, `SqlInspect`, `ListUpsertDuplicates`, and `StatementTables`, which
  throw for what they do not know, in the renderers, and in `CheckSqlWriter` if a check or a policy may hold it.
- What goes down the tree is entered once for each link of a chain (`a && b && …`, `a + b + …`), up to 512 times,
  on a stack that may have 1 MiB. Before the JIT optimises a method, its frame has room for every arm of its `switch`,
  so the arms of a chain call methods of their own. A method that was called some thirty times is compiled again with
  counters first, and that frame is larger still. `ColdNestingLimitTests` holds both. `SqlInspect` has no frame for a
  level of an expression: its walk keeps what is left to visit in a list. A block right inside a block still has one.
- The text that `CheckSqlWriter` writes for an expression that already exists cannot change: it is the definition of
  constraints in databases that nobody migrated. The one that changed is a chain of `??`, which was one `COALESCE` inside
  another (#409): who compares it with a database goes through `CoalesceText`. The comment of a policy keeps the old form
  (`PostgreSqlPolicyMark`), since a program knows its policy by that text, letter for letter.
- A chain of `??` is nested in the tree and one `COALESCE` in the SQL. `CoalesceChain` alone says which values it has, for a
  query and for a check, so that an index and its query have one text. Two links stay apart: one of a `Float` in a `Double`, where
  a whole number would skip the rounding to a `Float`, and one that is kept as another type of the database than the rest. Where one value has such a type and two columns
  stand otherwise in the key of their table, no link is taken apart: `PostgreSqlColumnCasts` then casts by the place in the key.
- Emitters loop over `SourceWriter.Renderers`, never `DialectRenderers.All`. A project of PostgreSQL alone has no SQL of
  SQLite, and no error about it ([077](../specs/077-postgres-only/spec.md)).
- The database of a project is what `GoodbDatabases` says (`TargetDatabase`), and never what packages it has.
- Every query is a `SelectBlock` over a table or over another block. Clauses apply in the order they are written, and
  one that cannot go in the present block seals it (`BlockSealer`, [026](../specs/026-let-and-subqueries/spec.md)).
- `pick n per key` closes the present block, as a page does. The block numbers its rows (`RowNumberExpr` with `PartitionBy`) and
  the next one keeps the first (`WithinFirstExpr`). The number is made in `QueryStages`, when the order of the blocks before is
  known. Why it is no `LATERAL` is in [094](../specs/094-pick-per/spec.md).
- An operand does not always come with the parentheses of its author: a member of `group { … }` is put as it is where it is read.
  The renderer adds them, by what the operand is (`RenderTerm`, `RenderNegation`, `RenderTested`, `Denied`). A new operator has to
  do so too, and to ask `AsWritten`, since SQLite writes nothing for some casts. An average is written as a
  quotient (`IsWrittenAsQuotient`), which the tree does not show (#355).
- A clause that may be left out is a `ConditionalExpr`, and an `or where` group an `AnyOfExpr` (102). An `AnyOfExpr` is one whole
  condition of a clause, alone or joined by AND as in `AggregateExpr.Filter`, and an operand of nothing else: with nothing on it is no condition, which no value says.
  `ComposeAnyOf` writes its parentheses and its ` OR ` as pieces of their own, which `SqlFragment.Among` asks for by how many
  clauses are on. There is one text for each clause, not one for each combination.
- PostgreSQL pulls up a subquery that only names a value (`(SELECT … AS "v")`), and copies the value to each place that reads the
  name. A query in the value then runs for each, and so does a call of a function of the database that is not `VOLATILE`. Name a value
  that is read more than once with `Named` of `PostgreSqlRenderer`, which ends the subquery with `OFFSET 0` where one of the two
  stands in it, and one that is written more than once with `ReadOnce` (#369, #384). Neither sees a query behind a column: of a view, or
  of a query in `from`. SQLite keeps a subquery that has no `FROM`.
- An average is a sum over a count, so its value is in two aggregates, where no subquery around the value serves. `AveragedValue`
  selects a value that runs a query or a call in materialized rows of their own when the block is lowered, where the dialect writes it
  twice (`WritesAveragedValueTwice`). It is no `ComputeJoin`, which PostgreSQL may compute once for two rows that give it the same. It
  sees a block that selects the average alone, as that of `average(from …)` over no group. In a group, which takes no query there, a call
  is made twice for each row by an average, and on SQLite by a `count` of distinct values that may be null. A `let` does not help, as
  one that is read once is written where it is read (#384).
- A key of an `order by` that may be missing has `NULLS FIRST` or `NULLS LAST` on PostgreSQL, and no usual index then. `PresentKeys` takes it
  off where the conditions of the same stage leave no row without it (#441), which a condition over the very expression of the key does. A
  position of a page (122) also counts those of the stages before, whose rows are the same. One with a `when` shows nothing, as the text of the
  `ORDER BY` is one for all the combinations. Some conditions that no row without the value meets are not judged, and keep the
  clause: the `on` of an inner `join`, one of an `update … take` that goes through a reference, which `WriteFilter` puts in an `EXISTS`, a
  `like`, and a whole number that is converted for the comparison (`ComparedWholeExpr`). Nor is what is under a `!`, or a `not in`, which a
  missing value may meet: that of a list parameter that is empty is met by every row. The order that a `List` has of its own is not
  judged. In doubt the clause stays: to lack it changes the order, and nothing says so.
- What a piece binds asks for nothing that the piece does not: a value is numbered where its placeholder is appended, so a
  guard on the value alone would shift every number after it.
- The tests of the generator assert the text of PostgreSQL. A change that was not meant to alter it has to leave it byte
  for byte.

- The queries of `from e in (…) also (…)` are a `CombinedSource` (098). `CombinedRowsPlanner` plans them, and the row that
  they give is an entity of no table. For the main `from` they are planned twice: once to know that row, and again in the
  statement. PostgreSQL finds the types of a `UNION ALL` two queries at a time, so whatever is not a column of the
  very type is cast, a `NULL` too.

- The body of a function that is written in GoodbQL is translated at each call (`FunctionCallTranslator`, `FunctionBodyScope`),
  with the operands of the call as its names, each in a `GroupExpr` unless it is one term. An argument that is read more than
  once and may change (`SqlInspect.MayChange`: a call of the database, or a query) is a `ComputeJoin` before the clause
  (`ComputedValues`). On PostgreSQL one that reads no column gets a condition over a column of the row (`PerRowOf`), or
  it is computed once for all the rows. A new clause that cannot take a `ComputeJoin` has to leave `Computed` out of its
  scope, and the call is then `ORM703` ([103](../specs/103-functions-in-goodbql/spec.md)).
- PostgreSQL takes no generated column in the expression of another one, so the expression of a kept member (116) has the body of each
  kept member that it reads, while a statement reads the column of each ([116](../specs/116-stored-members/spec.md)).
- A literal in the body of a computed member is a `WrittenValueExpr`, in the statement, and everywhere else a parameter: a plan of
  PostgreSQL made before the values are known uses an index over an expression only where the expression is the same.
  `MissingValues` says whether a body gives null for a null by itself; where it does not know, the value is guarded
  ([106](../specs/106-extensions/spec.md)).

- A `let` before `from` ([107](../specs/107-let-before-from/spec.md)) is planned by `LetsBeforePlanner`, in the names of the place
  around its query and never in those of its rows. What has to be one value is a `HeldBlock` of the statement (`PlanningContext.Held`), a
  materialized `WITH`, and is read as a `HeldValueExpr`; the rows of a named query are read from a `HeldSource` (`HeldQueryPlanner`).
  Their names begin with `$`, since a `WITH` with the name of a table would hide it. In a loop nothing is held in a `WITH`:
  PostgreSQL gives one value for all the outer rows there, and SQLite several inside one. The value is a `ComputeJoin` of the
  loop around, and so are the rows of a named query, packed in one value (`PackedRowsExpr`, read by a `PackedSource`): an
  array of records on PostgreSQL, a JSON text on SQLite, which holds no bytes. Their innermost block has a `ReadsRowExpr` for
  each key of the rows around, or a plan would keep the rows of one outer row for the next.
- What is computed from a held value is held too (`SqlInspect.ComputesFromHeld`). Under a policy PostgreSQL filters by it, row by row, and
  searches the index by a held value that is read as it is (#406). `SqliteRenderer.LowerHeld` writes one that reads `now()` back in its place.
- `LetUses` counts the places that read a name, once for each place of the SQL. A place inside a loop which the `let` is outside of
  counts as two.
- A `join` along a relation ([120](../specs/120-join-by-path/spec.md)) gives its alias to the path, so that `j.owner` reads the row of `o`
  (`VisibleNames.Followed`), only where the two are surely one row. A `left join` with an `on`, or of a reference that is not optional, is
  not such a place: the alias may be missing where the path has a row, or where a policy hides it, and the path is joined by itself. What reads a path asks
  `UnitScope.Following` at each reference, and joins it (`PathRow.Next`) only where there is no such row; `UnitScope.Follow` is for the `join` that says it.
- After `join b in j.backup`, `b` is there and the path through `j.backup` is still optional: `b.company` is an `INNER JOIN` and `j.backup.company` a
  `LEFT JOIN`, or a policy that hides the company would take the row away. They are two joins, `"b.company"` and `"b?.company"`, as an alias is joined once
  and the first that is read would decide for both.

## Columns, types and casts

- `ColumnTypeTable` is the one place that says the column of a type. A column of another type (`@postgres::column_type`)
  is a `StoredColumn` in the tree. What is computed from it has none.
- Cast what meets a column, and never the column: a cast column does not use its index (`PostgreSqlColumnCasts`,
  [044](../specs/044-column-types/spec.md)).
- The shared part of an optional reference has a value also without the reference, so it is read under a guard
  (`GuardedExpr`), which keeps its index from being used. `SharedPartGuards` takes the guard off only where another
  condition that has to hold needs the own part. `Stage.Conditions` and `WriteFilter`
  pass it the conditions of a block. It never takes a guard off under `!` or `||`: the bare comparison is false where the
  guarded one is unknown.
- A cast has no size (`ColumnCast`). PostgreSQL rounds a value that is cast to `numeric(10, 2)` and says nothing.
- For the same reason a `Decimal` with more places than its column is refused in C# (`DecimalPlaces.Within`,
  `DecimalLimit`). A new way to send a decimal has to pass there ([079](../specs/079-sized-types/spec.md)).
- The type of C# that the user gave to a scalar follows a value through `SqlInput.Converted`. A value that is computed,
  or of a wider type, has none ([045](../specs/045-csharp-types/spec.md)).
- Values of a query are parameters, literals included. Only checks, defaults and migrations write a value in their text.
- The column order of an entity is that of `EntityColumns`, for the DDL, the reader and the `INSERT`.

## Constraints and checks

- `@postgres::check` and `@sqlite::check` hold in one database. What lists the constraints of a database asks
  `ConstraintDef.IsIn` (in the model, `ConstraintModel.Database`).
- `@check(…, language: "sql")` is SQL that Goodb does not read. `CheckSql` keeps it inside its parentheses, and nothing
  else is looked for in it ([061](../specs/061-sql-checks/spec.md)).
- `SqlPieces` reads the quotes, the comments and the parentheses of SQL for those checks and for the `sql` blocks of
  migrations. The scanner of the migration grammar (`tooling/grammar/goml-tree-sitter/src/scanner.c`) is the same rules
  in C, and both are held by `tests/Goodb.Language.Tests/Migrations/sql-block-cases.json`.

## One database is not the other

- PostgreSQL reads a zone that it does not know as one of POSIX (`-03:00`, `XYZ+3`), with the sign the other way round,
  so a zone of a column is guarded in the SQL (`NameOrRefused`). The text that the guard gives for a wrong one must be
  refused by PostgreSQL: a message, as `no zone: -03:00`, would itself be read as a zone. A parameter or a value of the
  session is not guarded there: generated code judges it (`SqlBind.NamesTimeZone`, `TimeZoneName.Require`). A `with`
  binding keeps its guard, and is judged too where `CallerValues` turns it into what the caller gave. Both read
  `TimeZoneShape.Pattern` ([093](../specs/093-time-zones/spec.md)).
- `datetime(day, time, zone)` is `(day + time) AT TIME ZONE zone` on PostgreSQL and `goodb_instant` on SQLite, which has to find
  by itself what PostgreSQL gives for a time that the clocks skip or show twice: the later of the two instants. `PlaceInstant`
  tries the offsets of a day before and of a day after ([109](../specs/109-datetime-of-a-place/spec.md)).

- A `Date` with a number of days (117) is an `ArithmeticExpr` with `IsOfDays`. PostgreSQL writes `+` and `-`
  alone and goes on past the year 9999. `date()` of SQLite gives `NULL` there, so SQLite calls `goodb_add_days`, which fails. The last
  day of C# is `infinity` on PostgreSQL, and a date computed there is never equal to it. On SQLite both have the same text, so there
  `goodb_add_days` refuses it as a result too ([117](../specs/117-days-of-a-date/spec.md)).

- An instant with a duration (126) is an `ArithmeticExpr` with a `Unit`. `timestamptz ± interval` is STABLE on PostgreSQL, which an
  index refuses, so what the schema holds (`IsHeldBySchema`) makes the sum on the clock of UTC, and a query that reads the computed
  member writes the same. The short form, everywhere else, is not that expression to the planner. SQLite calls `goodb_add_seconds`:
  `strftime` keeps three digits after the second, and the text has six ([126](../specs/126-durations/spec.md)).

- `InstantRanges` bounds a stored instant beside a condition over its day, for the index. It is asked where a `WHERE` is
  written, before the block is lowered, so that on SQLite the bounds go in the materialized step. A bound that is `NULL`
  or strict loses rows at the ends of the calendar: PostgreSQL has `infinity` there, and `date()` of SQLite gives `NULL`.

- SQLite has no function of its own for part of the language. The provider registers `goodb_*` on each connection
  (`ConnectionFunctions.Register`), and SQL that uses a new one works only after it is registered there.
- A row lock belongs to the block that chooses the page, and `skip` is refused with it, since PostgreSQL locks the rows
  that `OFFSET` passes over (`RowLockRefusals`, [059](../specs/059-row-locks/spec.md)). The row of a path that is locked is joined in that block, and
  what is read of it comes from there: a join of the outer block would read it as it was before the lock waited
  ([121](../specs/121-lock-for/spec.md)).
- An `update` with `take` chooses its rows in a materialized CTE (`UpdateSelection`), and never in an
  `IN (SELECT … LIMIT …)`, which PostgreSQL may run again and then changes more rows than `take` says. The CTE stands
  first, so its parameters are numbered before those of `set` ([088](../specs/088-bounded-update/spec.md)).
- A target of `matched by` that is a partial index repeats the condition of the index (`ConflictTarget`).
- A column whose nulls are the same (101) is compared by `SameKeyValueExpr`, whose form in each database is the one that uses
  the index. PostgreSQL uses it for `a = b OR (a IS NULL AND b IS NULL)` in a `WHERE`, not in the `ON` of a join, so a list
  asks it in a `LATERAL`. `IS NOT DISTINCT FROM` uses none, and has no hash: `ARRAY[a] = ARRAY[b]` has one.
- A position of a page (`PagePosition`, [122](../specs/122-page-after-a-row/spec.md)) is a comparison of rows where its keys go one way.
  PostgreSQL seeks it in an index. SQLite seeks it by bare columns alone: where the first key has a collation, as each
  `Decimal`, or is computed, it scans the index, so the renderer bounds that key by itself too. With directions that differ, the bound
  and the `OR` are two conditions of the `WHERE`, since a `Decimal` inside one condition is isolated in a subquery.
- Prove a change on both databases: a test in `tests/Goodb.Providers.ConformanceTests` runs on the two
  ([testing](testing.md)).
