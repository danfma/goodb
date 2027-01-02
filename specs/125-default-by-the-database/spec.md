# Feature 125: `@default` is filled by the database

`@default(now())` says that the database fills the value, and the `insert` wrote it all the same. Nobody could then give a role the
right to write the other columns alone, and a default that the table had of its own never got to a row. Decided by the owner in issue
#438. It changes what [029](../029-schema-values/spec.md), [037](../037-value-collections/spec.md) and
[066](../066-lengths-and-defaults/spec.md) say of an `insert` that leaves a member out.

```goql
entity Note {
  id: Uuid @primary
  what: String
  kind: String @default("plain")
  tags: List<String>
  created_at: DateTime @default(now())
}

mutation add(id: Uuid, what: String) { insert Note n { n.id = id; n.what = what } returning n }
```

```sql
INSERT INTO "library"."note" ("id", "what") VALUES ($1, $2) RETURNING …
```

## The insert

- **FR-001**: An `insert` that leaves out a member with `@default`, or a collection in a column, leaves the column out. It is so for a
  literal, `now()` and a function, in every form of `insert` and in the data statements of a `.goml` file. No option, and no new word.
- **FR-002**: An `insert` with no column left is `INSERT INTO … DEFAULT VALUES`. It is one that gives only a collection with a table of its own, as
  an `insert` that gives nothing is an error.
- **FR-003**: What `returning` gives, and what a `with` holds, is read from the row. There is no statement more.
- **FR-004**: A function is called by the table, once for each row that gives it no value, as it was by the statement.

## What Goodb still writes

No table has these, or the one of some database does not use what it has:

- **FR-005**: `@default(session.x)`. SQLite has no session, and on PostgreSQL the value is checked before the statement is sent.
- **FR-006**: The first version of `@concurrency`, and the `index` of a `List`.
- **FR-007**: The default of a key of one whole number, **on SQLite alone**. Such a column is the number of the row: SQLite gives it the
  next one and never looks at its `DEFAULT`.
- **FR-008**: A value that the same statement has to know before the row is written: a column of the key of `matched by` with
  `else keep`, or with a list, where the statement looks for the row, or for the same key twice, by it; a column that the condition of
  a partial index reads there; what joins the rows back to the items for `order by`; the owner of a list whose position is computed; and
  a member that a reference shares, which the key that is given is held to. Were the column left out, the statement would look by the
  value of the schema, and the table might write another.
- **FR-009**: A function without a name in a database gives its table no `DEFAULT` there. A unit that would leave the member to it throws,
  as before.
- **FR-013**: The XML documentation of a mutation names under "Filled by the database" what the insert leaves out, and not what this section
  has it write.

`matched by … else update` of one row reads nothing of this: the database knows the row that it was to insert, with its defaults.

## The table

- **FR-010**: `status`, `apply` and `baseline` say when a table lacks a `DEFAULT` that the migrations have, or has another one
  (`ORM645`), with the `ALTER TABLE … SET DEFAULT …` to run, or on SQLite what to rebuild. It is a difference like that of a constraint:
  `status` is `Diverged`, and `apply` says it after it ran and does not stop for it.
- **FR-011**: The two are compared by the value that they give, and not by their text: `'plain'::text`, `CURRENT_TIMESTAMP` for `now()`,
  and `ARRAY[]::text[]` for the empty collection are the same. Only constants of the types that PostgreSQL brings and the clock are
  computed for it. Nothing that somebody may have defined, as a function, an operator or a domain, is ever run: PostgreSQL reads and
  compares defaults with `search_path` set to `pg_catalog` alone (ahead of `pg_temp`) for that transaction, so a role searching a user
  schema first neither runs a user function nor mistakes it for a built-in one. Anything else is compared as PostgreSQL writes it, over
  a temporary copy of the table. Where that copy cannot be made, a warning says that it was not compared.
  The size of the column takes no part, as a cast to it would cut two texts to the same one.
- **FR-012**: Nothing is said of what FR-005 to FR-007 name or of a kept column. For an `external entity`, `ORM436` refuses a missing
  default, and `status`, `apply` and `baseline` warn when the table has another `DEFAULT` (or a generated or identity column) without
  making the state `Diverged`.

## What was looked for

- Every default of the schema is a `DEFAULT` of the table that a migration makes, on both databases, but those of FR-005 and FR-009.
- `ALTER TABLE ADD COLUMN` of SQLite takes no `DEFAULT` that is computed while the table has rows. The migrations rebuild the table then, so
  the column has it.
- A column that is filled with a value for the rows that are there (`add c: T = value`) is left with the `DEFAULT` of the schema.

## What it does not do

- It is a break for a table that was adopted without the `DEFAULT`: a required column fails with `23502`, and an optional one stays empty.
  `status` says each, and is to be run before the update.
- A migration history with a `declare { … } run { … }` block that created or altered a column without its `DEFAULT`, followed by a data
  `insert` that leaves the member out, now leaves the column to the table: on a new database an optional column gets `NULL` instead of
  the declared default, and a required column fails with `23502`. For a history not applied yet, add the `DEFAULT` inside `run { … }`
  (and run `goodb migration lock`). For a history already applied elsewhere, add a new migration with `SET DEFAULT` (or a table rebuild on
  SQLite) and an `update` of the rows.
- The SQL of a data statement that was applied has the values of before. `mark --converted` says the difference and asks for `--accept`.
