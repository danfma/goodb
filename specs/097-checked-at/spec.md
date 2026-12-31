# Feature 097: A foreign key that is checked at the end of the transaction

Two entities that need each other could not both have a required reference, since each statement checks the foreign keys of
its rows. Decided by the owner in issue #145.

```goodbql
entity Team   { id: Uuid @primary; captain: Player @checked_at(commit) }
entity Player { id: Uuid @primary; team: Team }
```

```sql
FOREIGN KEY (captain_id) REFERENCES player (id) DEFERRABLE INITIALLY DEFERRED
```

## The annotation

- **FR-001**: `@checked_at(commit)` stands after a to-one reference, wherever `@when_deleted` is taken, in any order with it.
  `commit` is its only word. Anything else, and the annotation in an `external entity`, whose foreign keys Goodb never
  makes, is `ORM684`.
- **FR-002**: With `@when_deleted(restrict)` it is `ORM685`: both databases check `RESTRICT` at once, also in a deferred key.
  `delete` and `null` go with it, and act at once.
- **FR-003**: `unique` does not take it. SQLite has no such thing, and PostgreSQL lets no `matched by` use one.

## Sessions

- **FR-004**: The failure comes at the commit, as the exception of the driver, and where no transaction is open with the
  statement. After a commit that failed, no transaction of the session is left on either database. SQLite keeps it open by
  itself; the session rolls it back.
- **FR-005**: A transaction of the application is not ended for it: its commit is its own, and so is what SQLite leaves.

## Migrations

- **FR-006**: `create` writes the change as an `alter` of the member. PostgreSQL alters the key
  (`ALTER CONSTRAINT`), which reads no row and keeps what a database that was taken over has there, as an `ON DELETE` that
  no migration says. A key that is not there fails, as a rename does. With a change of the delete rule the key is made
  again. SQLite builds the table again.
- **FR-007**: `baseline`, `status` and `apply` compare it. A key that the schema has at the commit and the database at each
  statement is `ORM598`: rows that need each other would fail. The other way round is a remark, as for a delete rule of a
  database that was taken over (084). `DEFERRABLE INITIALLY IMMEDIATE` is checked by each statement, since Goodb never
  sends `SET CONSTRAINTS` for a unit.
  Where the time alone differs, what `ORM598` tells to run alters the key (`ALTER CONSTRAINT`; on SQLite, the clause with
  the time added), so that nothing else of it is lost. A key that is made again keeps the delete rule and the time that
  the schema does not declare, and the message says what cannot be kept: `ON UPDATE`, `MATCH FULL`, `SET DEFAULT`,
  `SET NULL` of a column that the declared key does not have, and on PostgreSQL a `DEFERRABLE` that is not deferred, which
  means nothing on SQLite.
- **FR-008**: On SQLite, a rebuild that would lose an adopted time of the check is `ORM249`, as for an adopted delete rule.
- **FR-009**: PostgreSQL refuses to alter a table while a check of its rows waits (`55006`). In a schema with such a key, a
  change after a data statement or a `sql` block is preceded by `SET CONSTRAINTS ALL IMMEDIATE`, and the rows that come
  after it by `… DEFERRED`. The statements over a table with a forced policy run with `IMMEDIATE`, because the policy is
  lifted by altering the table: rows there that need each other cannot be written by data statements, and
  rows of other tables that still wait are checked by it too. What a `sql` block does is not known: one that alters a table
  after rows were written has to begin with `SET CONSTRAINTS ALL IMMEDIATE;` itself, since to send it before every block
  would forbid a block to write a row that another one needs. That holds until the end of the transaction, so the first
  data statement after a block is preceded by `… DEFERRED`, whatever the time was before the block.
