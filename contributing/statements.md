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
- `returning` promises no order without `order by row` ([080](../specs/080-insert-results/spec.md)). PostgreSQL joins
  the rows back by position or key in one statement; SQLite inserts one item at a time.
- Two items of a list that meet one stored row are an error. PostgreSQL tells it by itself only without a condition, and
  SQLite never does, so the renderers count the keys (`InsertedRows`), and an insert of one item at a time looks for
  them before the first (`SqliteRenderer.RenderDuplicateTargetCheck`).
- A query without `from` that gives no row, or several, throws ([056](../specs/056-several-results/spec.md)).

## A new kind of statement

`StatementCommands` says which commands (`select`, `insert`, …) a statement runs on each table with a policy. What it
does not know counts as all of them, so a session without values is refused more than it should be. A statement that
starts to read rows has to be told there too ([069](../specs/069-policy-commands/spec.md)).
