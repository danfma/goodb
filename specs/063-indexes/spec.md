# Feature Specification: Indexes, and `on conflict ignore` Without a Target

**Feature Branch**: `063-indexes`

**Created**: 2026-12-27

**Status**: The syntax is approved by the owner. What this text decides beyond it is listed under
[Decisions of this text](#decisions-of-this-text).

## Summary

```goql
@index(tenant_id, created_at desc)
@index(status, where: status == "open", name: "ix_ticket_open")
@unique(venue, name, where: deleted_at is null)
@postgres::index(tags, using: "gin")
entity Ticket {
    id: Uuid @primary;
    tenant_id: Uuid;
    email: String @index;
    …
}
```

```goql
insert Product p { … } on conflict ignore
```

## Part 1: indexes

### Where an index is written

- `@index(members…)` stands in front of an `entity`, an `abstract entity` or a `trait`. Who extends the template has the
  index, over its own table, as with `@unique`.
- `@index` after the type of a member is an index of that member alone. It names no member.
- An entity may have as many as it needs. A `scalar` takes none: an index is of a table.
- Members stand in the order of the index, each followed by `asc` or `desc` if wanted, as a term of `order by`. The
  language writes no `nulls first` / `nulls last` in `order by`, so an index has neither: each database keeps its own
  place for NULL.
- A reference stands for its columns, in the order of the key of its target; its `desc` applies to each of them. One part
  of it is named as in a key ([096](../096-index-members/spec.md)).
- A collection of values is a column, and may be a member of an index. A collection of entities has no column, and a
  `JsonText` has no order in PostgreSQL: both are `ORM508`, as are a collection with a table of its own (048) and a member
  named twice.
- A column that several members bring (a shared part of composite references, 040) is taken once, at its first place, in
  the key and then in `include:`. A member that brings no column of its own is `ORM508`, which says to leave it out:
  `@index(tenant_id, child)` is accepted, and `@index(child, tenant_id)` is not. In `include:`, one whose columns are all
  in the key is `ORM510`.

### `where:`

`where:` is a condition of GoodbQL over the members of the entity, checked as that of `@check(…)` without quotes: the
same names, operators and literals. What a database refuses in an index is refused when the schema is built (`ORM509`):
a path through a reference, another entity, a subquery, a parameter, `std::now()` and `session::`. An unknown member is
the `ORM` of `@check`.

### `where:` in SQL

```goql
@index(at, where: "deleted_at IS NULL", language: "sql", name: "ix_live")
@unique(code, where: "lower(status) = 'open'", language: "sql", name: "item_open")
```

What GoodbQL cannot say is written in SQL, by the rules of a `@check` in SQL (feature 061), with the same reader:

- without `language:` a text is GoodbQL; `"goql"` and `"sql"` are the values (`ORM500`), and `language:` without `where:`
  is `ORM109`;
- SQL is a text (`ORM501`) with a `name:` (`ORM502`), written into the statement in parentheses, and refused only where
  it would leave them (`ORM503`). Goodb reads nothing of it: it names columns, and what a database refuses in it
  (`now()`, a subquery) is refused when the database reads it;
- it holds in both databases for `@index` and `@unique`, and in PostgreSQL alone for `@postgres::index`.

`name:` is demanded, as for a check, although an index has a derived name. It is the more conservative rule, and a
derived name would follow a column that is renamed, so that SQLite would create the index again from SQL that still says
the old name. An index with SQL in a `trait` or `abstract entity` that two entities of one schema extend therefore has one
written name twice (`ORM032`): declare it on each entity.

A column that is renamed leaves the SQL as it is written. Both databases rewrite the index that they hold. `create` says
beside a rename that the text has to say the new name, and **SQLite does not build the table again** while its index no
longer says what the schema says (`ORM249`): remove the index, or add it with the new SQL, in that migration or before
it. SQLite refuses to drop a column that the text names, while PostgreSQL drops the index with the column, without a
word. A statement that removes an index or a check in SQL and adds it again makes it again, also with the same text:
the database may have it over a column that was renamed since, whose old name another column has.

### `@unique(…, where: …)`

A `@unique` with `where:`, in front of the entity or after a member, is a **partial unique index** and not a constraint:

- no foreign key, `Map` key, `GetAsync` or shared part of a reference relies on it;
- it takes no `desc`, because a `@unique` without `where:` takes none;
- its name ends in `_key`, as that of the constraint would;
- over a table with a policy that lacks what the policy compares, it is warned of as the constraint is (`ORM361`): a refused
  insert tells that the value exists where the policy does not reach.

`@primary` takes no `where:`.

### On an `external entity` (049)

Goodb makes nothing in the table of an external entity, so an `@index` or a `@postgres::index` there, its own or
inherited from a template, would be made by no one: it is `ORM551`, as a policy there is `ORM433`. A partial `@unique`
says that the table has that unique index, as the other constraints of an external entity are said: it is a target of
`on conflict`, and neither `EnsureCreated` nor a migration creates it or looks for it.

An `adopt` makes nothing either, so `create` leaves out of it each index that the `external` declaration did not have,
and adds it in an `alter entity` after it, as it does with the policies. A table that already has an index of that name
refuses it, and nothing is applied: write `adopt` in place of its `add` (below), which checks it. One that the table has
under another name is not seen, and is made beside it.
An index that the `external` declaration did have stays in the `adopt` with the `name:` that the entity gives it, so
that name has to be the one in the table: `apply` and `status` say when it is not (`ORM574`). A partial `@unique` that is added, changed or removed on an
entity that stays `external` makes `create` declare the entity again.

### `@index` never changes the meaning

Nothing that is generated in C#, and no query, is read otherwise because an index exists. `@unique` without `where:`
stays the constraint it was.

### What only PostgreSQL has

```goql
@postgres::index(tags, using: "gin")
@postgres::index(tenant_id, include: (status, total))
```

- `using:` is one of `"btree"`, `"hash"`, `"gin"`, `"gist"` and `"brin"`. `include:` is a member, or members in
  parentheses.
- `@postgres::index` is an index of PostgreSQL alone: SQLite creates nothing for it. `where:` and `name:` mean what
  they mean in `@index`.
- What the access method does not take is refused at the build (`ORM510`): `desc` with any method but `btree`,
  more than one member with `hash`, `include:` with a method other than `btree` and `gist`, and a member that is both
  in the key and in `include:`.
- `using:` or `include:` on `@index` or `@unique`, and `@sqlite::index`, are `ORM510`.
- Whether the access method has an operator class for the type of the column is left to PostgreSQL: a `gin` index over
  a `String`, say, needs an extension, and `apply` fails as PostgreSQL does.

### Names

A name that is not given is made as those of the constraints are: `{table}_{columns}_idx` for an index, and
`{table}_{columns}_key` for a partial unique one, cut at 63 bytes with a hash of the whole where it does not fit. It
never depends on the order of the declarations. Two declarations that say the same are one index. Two that write the
same `name:` are two, and `ORM032`, as two constraints of one name are. Two that say something else and would have one
name are `ORM032`, and one of them needs `name:`. SQLite has one set of names for the indexes of every module, so a `name:`
that two modules write is `ORM032` too, also where the project is of PostgreSQL alone.

An index shares the names of its schema with tables, keys and `unique` constraints in PostgreSQL. SQLite has one set of
names for the whole file, so there the derived name of an index of a table that is not named by `@table` carries the
module as the table does (`app.ticket_status_idx`); a name written with `name:` is kept as it is.

### Creating a database

`EnsureCreatedAsync` creates the indexes of a table after it, with `IF NOT EXISTS`. On a table that exists, it creates
the ones that are missing by name and leaves the others. PostgreSQL looks each name up first (`to_regclass`), as
`CREATE INDEX IF NOT EXISTS` locks the table and asks for its owner even where the index is there.

### Migrations

A migration says an index in the words of the schema:

```goql
create @index(status, where: status == "open", name: "ix_ticket_open")
entity Ticket { … }

alter entity Ticket {
  add @index(tenant_id, created_at desc);
  remove @index(name: "ix_ticket_open");
}
```

- `add` and `create entity` (also after a member there) bring an index. `remove @index(name: "…")` takes away the index
  of that name, a partial unique one included; the name is the one that PostgreSQL has, written or derived.
- A member restated by `alter` or `restore` says no index: indexes are added and removed by themselves. Writing one
  there is a diagnostic.
- `create` writes `remove` and `add` for what differs. A changed index is removed and added.
- A dropped index loses no data: no `drop` and no `--allow-destructive`.
- A partial unique index that is added over rows that repeat makes `apply` fail (`ORM244`), as an added `@unique` does;
  `create` warns of it in the same words.
- A member that is renamed keeps its indexes, which follow it. A derived name follows the column and the table: on
  PostgreSQL the index is renamed where the new name is free, and dropped and created otherwise; SQLite, which renames
  no index, drops and creates it.
- A member that is dropped or kept takes the indexes that name it, in their members or in their condition. A kept entity
  keeps its indexes, whose names stay taken.
- A table that moves to another database schema has its indexes dropped and created.
- `create` says a name that an index of a kept table still has, as it says that of a constraint, and tells beside a `rename`
  that it suggests which named indexes and checks the rename takes along. What else changes in one is for the next `create`.
- A database that took the migrations in another order is refused (`ORM242`) when it would be left with other indexes.
- A rebuild of a SQLite table keeps the indexes: those of the migrations that stay are made again, and so are those
  that a person made. SQLite refuses to build a table again when the condition of one of the indexes is SQL, its text
  in the database is not that of the schema, and either the renames of that rebuild changed it or it names other columns
  of the table than the schema does: a column has moved. **Limit:** an index made by hand and adopted whose condition
  names other columns than the SQL of the schema is so refused; removing it and adding it again ends that. And the
  columns of one condition that exchanged their names among themselves, in any order, in an earlier statement that built
  nothing, are not seen.
- `baseline` records without running, as for everything else: an index that is missing stays missing (`EnsureCreated` or
  the SQL of `script` creates it), and a migration that removes it does not fail for that. `script`, `rebase` and replay
  treat an index as any other part of the schema. What the database has is looked at, as below.

### What a database has

`status` compares each index of the applied migrations, of the entities that are live and not `external`, with the catalog:
one that is missing, or is another one, is `ORM574` and `Diverged` (exit 1). The diagnostic names the table, the index, what
differs and the statement that makes it. `apply`, once it ran, warns of the same, and so does `baseline`, for the migrations
that it records. `mark` looks at nothing.

The index of that name is looked for in the schema of the table (SQLite: in the file). Compared are: the table; the columns
of the key in order, with their direction and the place of NULL; unique or not; the access method and `include:`, as a set
(PostgreSQL); `NULLS NOT DISTINCT`, which no index of Goodb says; validity (`indisvalid`); and whether there is a
condition. Operator classes and collations are not compared.

**The text of a condition** is compared when the rest of the index agrees (issue 70). On PostgreSQL, what `pg_get_expr`
says of the index is compared with what it says of the declared one, built over a temporary copy of the table inside a
transaction that is rolled back; two texts that differ are read once more, for PostgreSQL does not always write a text as
it writes what it read from it. On SQLite the tokens of the `WHERE` are compared (layout, comments, quoting, case, outer
parentheses, `!=`). In `status` and `baseline` a condition that differs is a warning, and in `apply`, for an adopted
index, `ORM575`. One that cannot be compared is a warning with its reason.

So no index that Goodb creates is ever told as another one.

### `adopt @index(…)`: an index that the database has

`create @index` over an index that is there fails with `42P07`, and `baseline` is only for a database without history
(`ORM250`). In a migration, `alter entity` takes:

```goml
alter entity Sale {
  adopt @index(at desc, code);
  adopt @unique(code, where: deleted == 0, name: "live_code");
  adopt @postgres::index(tags, using: "gin");
}
```

- It takes the forms that `add` takes. `adopt` of anything else is a syntax error.
- For the replay it is `add`: nothing is left for `create` to write. `create` writes `add`, as it looks at no database;
  who knows that the database has the index changes the word.
- `apply` looks for it **before anything of the migration runs**, by the comparison above, so against the database as the
  migrations before left it. One that is missing or is another is `ORM575`, and nothing of the migration runs.
- So the whole migration leaves what the index is over as it was: one that makes, drops, renames or moves its table,
  renames, drops or makes again a column of its key, its `include:` or its condition, or removes an index of its name from that table is
  `ORM243`, which says the way out. An index of another name that says the same and is removed beside it is dropped.
- An `adopt entity` of the same migration that declares again a member of the index over the same column is refused in the
  same words, as if the column were renamed: write the `adopt @index(…)` in a migration of its own, after that one.
- It runs no SQL. `script` writes none either, and looks for nothing: `status` says afterwards what is missing.
- The condition is compared, as `status` compares it, and one that differs is `ORM575` (issue 70). One that cannot be
  compared is a warning with its reason. `script`, which looks at no database, says that it was not compared. The operator
  classes and collations of a unique one are not compared, which changes what it takes for one value, and is said.
- `@postgres::index` adopts nothing on SQLite, which holds none.
- It is not part of `declare` (`ORM243`).
- The error of a `CREATE INDEX` that finds its name taken says that `adopt` exists.

`CREATE INDEX CONCURRENTLY` cannot run in a transaction and is **not** offered (open).

### Naming a partial unique index in `on conflict`

PostgreSQL and SQLite want the condition of a partial index in the conflict target. The author does not have to repeat
it:

- `on conflict (t.venue, t.name)` names the primary key or `unique` constraint over those members if there is one, as
  before. Otherwise it names the **one** partial unique index over them, and the build writes its condition.
- Two partial unique indexes over the same members, and no constraint, are `ORM512`; `where` picks one:
  `on conflict (t.venue, t.name) where t.deleted_at is null ignore`. The condition is compared with those of the
  indexes by the SQL that each gives, so it has to say the same in the same order.
- A `where` that is the condition of none of them is `ORM511`; a `where` on a target that is a constraint is `ORM514`.
- An index whose condition is SQL is chosen when it is the only key over those members: the build writes its text, and
  both databases find the index by it. A `where` of a query is GoodbQL, so it cannot pick between such an index and
  another over the same members (`ORM512`).
- A partial unique index over members among which is the one `Int` or `Long` key is no conflict target (`ORM093`): SQLite
  reads the list as the row id and finds no index.
- Members that are neither a key nor a partial unique index stay `ORM090`.

## Part 2: `on conflict ignore` without a target

`insert Product p { … } on conflict ignore` leaves the row that exists when any unique key conflicts (primary key,
`unique` constraint or partial unique index), and the method gives null. It is `ON CONFLICT DO NOTHING` on both
databases. A violation of anything else (NOT NULL, CHECK, foreign key) fails as before.

What the form with a target has, this has too: a nullable result; no `returning` of one optional member (`ORM093`); no
`with` binding (`ORM092`); shared parts and policies act as for the target form. An insert that leaves a list position to
be computed, of an entity with a unique key over that position, is refused as with a target: two writers that compute one
position would be told that the row exists.

`on conflict update` without a target stays an error (`ORM513`): PostgreSQL has to be told which row to update, and
there may be one per key that conflicts.

## Diagnostics

| Id | What |
| --- | --- |
| `ORM508` | A member that cannot be in an index |
| `ORM509` | A condition that no index can have |
| `ORM510` | An access method, `include:` or database that an index cannot take |
| `ORM511` | The `where` of a conflict target is the condition of no index |
| `ORM512` | A conflict target that two partial indexes fit |
| `ORM513` | `on conflict update` without a target |
| `ORM514` | A `where` on a conflict target that is a constraint |
| `ORM551` | `@index` or `@postgres::index` on an `external entity` |
| `ORM574` | An index of the applied migrations that the database lacks or has as another one, in `status` |
| `ORM575` | A migration adopts an index that the database does not have as it says it |

`ORM032`, `ORM090` and `ORM244` are used as they are.

## Editors

Hover, semantic tokens and definition answer for the member names of `@index`, `include:` and the condition of `where:`,
and for the condition of a conflict target. The Tree-sitter and TextMate grammars read the new forms.

## Decisions of this text

Taken without the owner, each the more conservative reading:

1. The author does not repeat the condition of a partial index in `on conflict`; `where` is there to pick between two.
2. `@postgres::index` creates nothing on SQLite, as `@postgres::policy` and `@postgres::column_type` concern PostgreSQL
   alone.
3. `@unique(…, where:)` takes no `desc`.
4. `remove @index` names an index by its name only.
5. Keeping a member drops the indexes that name it, partial unique ones included.
6. No index is created that the schema does not say, foreign keys included.
7. A condition in SQL takes `name:`, and `on conflict` may choose a partial unique index with one.

## Open

- Operator classes (`gin_trgm_ops`, `jsonb_path_ops`, …), expressions and functions as members, `nulls first/last`.
- `CREATE INDEX CONCURRENTLY`.
- A way to pick, in `on conflict`, between two indexes over the same members of which one has a condition in SQL.
- `spgist`, `WITH (…)` storage parameters, tablespaces.
