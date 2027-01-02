# Statements, Batches And Transactions

For who changes how a unit of several statements runs, planned in `src/Goodb.Language/Command`, written in
`src/Goodb.SourceGeneration/Command` and run by `src/Goodb.Core` and the providers.

## Batches

- Statements of a `with` block that need no value from the database go in one round trip
  ([053](../specs/053-batched-commands/spec.md)). `StatementRuns` cuts the block in runs: a new kind of statement, or a
  new reason to look at a result before the next one, is told there. `CallerValues` says what is known before anything
  runs.
- Everything that has to hold before a statement (policies, roles, values of the connection) is asked for all the
  statements of a batch before the first one is sent.
- A batch is sent once, and takes no statement after a call took it (`BatchClaim`).
- A run never crosses the border of an `atomic` block.

## The filter of a write

- `WriteFilter` gives null, and no command is planned, when a condition was not translated. What is wrong may have been said with
  the schema alone, so do not go by whether something was reported: a condition left out writes more rows.
- `any(from …)` and `all(from …)` are planned as those of a query, by `WriteQueries`
  ([104](../specs/104-any-in-mutations/spec.md)). The planners of a query are in the scope only while one is read, so that nothing
  else of a mutation reads a collection. The row then needs its alias, and its columns in that condition are written with it.
- The aggregates in the `set` of an update go the same way, through `WriteAssignments`
  ([112](../specs/112-aggregates-in-set/spec.md)), which gives null for the same reason.
- SQLite computes the `SET` of a row after it wrote the rows before it, so a query there would read what the statement itself wrote.
  An `UPDATE … FROM` computes every value first. That is why `RenderUpdate` adds a `FROM (SELECT 1)` there. An `UPDATE` with a
  query in its `SET` is never written for SQLite without a `FROM`.

## What an insert leaves to the table

- `SchemaFill` gives the value of every member that an `insert` leaves out, and `LeftToTheTable` takes out of the statement those that the
  table has a `DEFAULT` for ([125](../specs/125-default-by-the-database/spec.md)). Everything of a statement that compares, looks for
  or counts by a column works on the whole list. If you add such a reader, give its columns to `LeftToTheTable`: else it reads the value of the
  schema while the table may write another.
- SQLite never reads the `DEFAULT` of a key that is the number of the row. `InsertStatement.RowNumber` holds it, and its renderer alone writes it.
- A function in a `DEFAULT` runs inside the insert, and its errors are those of the statement: `InsertStatement.HasTableCall` keeps `21000` from
  being read as a key that is twice in the list.

## Transactions

- Goodb opens no transaction that nobody asked for. What has to be all or nothing is in `atomic { … }`, and
  `StatementSequenceEmitter` is what opens it ([070](../specs/070-atomic-blocks/spec.md)).
- One command that becomes several statements, as an `insert` with a table of its items, is all or nothing by itself.
- What C# finds wrong after a statement ran calls `ISession.ForbidCommit` before it throws. Otherwise somebody who
  catches the exception commits half of the work.
- A command whose count nobody sees, and that has to touch a row, checks it by itself (`PlannedCommand`).
- On the connection of the caller, a unit is a savepoint and `BeginTransactionAsync` is refused
  (`IDbSession.InCallersTransaction`, [051](../specs/051-existing-connection/spec.md)).

## Results

- An `insert` without `returning` emits no `RETURNING`, because that would ask for the right to read the table. It gives
  the count; in a `with` it still gives the key ([081](../specs/081-explicit-streams/spec.md)).
- The `returning` of an `update` or a `delete` gives every row, in the batch of its run (`StatementBatch.AddRows`), and with `one` the row or
  null ([114](../specs/114-one-row/spec.md)). Nothing takes the first of several: `OneRowProof` refuses a `one` that it cannot prove, and a new
  clause that may repeat a row has to be told there.
- What a `returning` names of a reference is planned as a `select` of the same members, by `ReturnedMembers` with `ShapePlanner`, and is refused where
  that needs a join. `ReturnedColumns` then asks the statement for each column once: the renderers of a `RETURNING` take plain and distinct columns,
  so the condition on the shared part of an optional reference is asked in C#. A list of plain members does not go this way.
- `returning` promises no order without `order by row` ([080](../specs/080-insert-results/spec.md)). PostgreSQL joins
  the rows back by position or key in one statement; SQLite inserts one item at a time.
- Two items of a list that meet one stored row are an error. PostgreSQL tells it by itself only without a condition, and
  SQLite never does, so the renderers count the keys (`InsertedRows`), and an insert of one item at a time looks for
  them before the first (`SqliteRenderer.RenderDuplicateTargetCheck`).
- A query without `from` that gives no row, or several, throws ([056](../specs/056-several-results/spec.md)).

- A `refresh` (099) gives nothing. The one that gives the result of the mutation is the last command that is none
  (`PlannedMutation.Terminal`), and the refreshes after it are `Following`. `SentRefresh` leaves it out of the batch on a database
  that keeps no rows of a view.
- The driver counts -1 rows for a statement that PostgreSQL counts none of, which `ChangedRows` makes 0.
- The call of a function that gives nothing (110) gives nothing either, and is always sent. It stays a statement of its own: PostgreSQL does not
  run it in a `WITH` that nobody reads, and in the `SELECT` of something else it reads the rows before it has the lock.
- A lock that ends with the transaction is asked for by `RequireTransactionForLock` before the first statement of the unit, since a
  batch without a transaction would take it and let it go.

## A new kind of statement

`StatementCommands` says which commands (`select`, `insert`, …) a statement runs on each table with a policy. What it
does not know counts as all of them, so a session without values is refused more than it should be. A statement that
starts to read rows has to be told there too ([069](../specs/069-policy-commands/spec.md)).
