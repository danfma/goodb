# Feature Specification: The Language of Migrations

**Feature Branch**: `031-migration-language`

**Created**: 2026-12-25

**Status**: Draft, waiting for the owner to read the syntax. Nothing is implemented.

**Input**: "Replace the JSON artifacts of migrations by an intermediate language, readable and editable, from which SQL is
made for each database when it is applied."

## What changed since the first version

The design and the open questions are the same. The text was checked against `main` with annotations, values that the
schema fills (029), collections (030), existing databases (027) and packages (032) in it.

- **Everything it depended on is in `main`.** `@default` and `@generated` now exist:
  [Values that the schema fills](#values-that-the-schema-fills) is new.
- **Diagnostics are `ORM230` to `ORM251`** (`ORM180` became `ORM230`, and so on; `ORM251` is new). 030 took the old
  numbers.
- **Constraint names are no longer numbered**, so a migration no longer needs `name:` on every `@check`, and
  constraints are compared by name as well as by what they say.
- **Renames**: a member or entity renamed with the column or table it had runs no SQL; the rule that says so when
  `@column` or `@table` arrives with the rename is [new](#rename).
- **New rules** for [weak points of the present engine](#what-the-present-engine-does-badly).
- **A data example did not compile** and was replaced: a `where` takes no literal of a date, time or `Uuid` today.
- The SQL shown is what the present renderers write, with the differences said.
- [Phases](#phases) is new, at the end.

## Summary

A migration is a text file, `migrations/0002_add_email.goqm`. It says what changes in **entities and members**, in the words
of the schema, plus data statements and raw SQL. SQL is made from it for each database when it is applied.

No snapshot is stored. Replaying the files in order gives a schema, and `goodb migration create` compares that schema with
the one of the project. A new database starts from the same files.

```goodbql
# migrations/0002_add_email.goqm
module app;

alter entity Customer {
  add phone: String?;
  rename mail to email;
  keep notes;          // left the schema; the column and its data stay
  drop fax;            // only ever written by a person
}

update Customer c where c.phone is null set { c.phone = "" }

sql(postgres) { UPDATE app.customer SET phone = trim(phone); }   // only on PostgreSQL
sql { DELETE FROM audit WHERE id < 0; }                          // on every database
```

Two things differ from the example in the request, and the owner should confirm them (Q1, Q2):

- The request writes `c.phone == null`. The predicate language (016) makes `is null` the **only** spelling and refuses
  `== null`. Data statements are GoodbQL, so they follow it.
- GoodbQL comments are `#` today. `//` does not parse. This feature adds `//` to GoodbQL; `--` is not a comment (it would
  collide with the two minus signs of `a - -b`). `#` stays.

## What this depends on

Checked against `main` on 2026-12-25 (`dac9d69`, after 032). Everything this text depends on is there.

| Depends on | Spec | Needed for |
| --- | --- | --- |
| Annotations (`@table`, `@column`, `@unique`, …) | 028 | The syntax of members |
| Predicates, literals, `is null` | 016, 025 | Data statements |
| `@default`, `@generated`, `@concurrency`, `overwrite` | 029 | Members and data statements |
| Database names and `@schema` | 027 | Names, `baseline` |
| The tool reads the compiled project | 014 | `create`, `status` |
| Packages for projects outside of the repository | 032 | How `.goqm` files reach the build |

A migration cannot declare what the schema cannot. A value for existing rows that the schema does not give is written in
the migration (`= value`, see [Required members](#required-members)).

## Words

- **Migration**: one `.goqm` file. Its **number** is its place in the order; its **name** and the **hash** of its content are
  its identity.
- **Replayed schema**: the schema that results from reading migrations 1..n, without a database.
- **Kept**: something that left the model and stays in the database with its data.
- **Lock**: `migrations/migrations.lock`. (The advisory lock of the database is called "the database lock" here.)

## Decisions taken by the owner

They are the base of this text and are not reopened: nothing real is deleted unless a migration says `drop`; a kept required
column loses `NOT NULL`; `create` writes `drop` and `rename` only as comments; `status` lists what was kept; `sql` and
`sql(dialects)`; `insert`, `update`, `delete` with literals, compiled against the schema at that point; order by file number,
no header, a gap or a repeated number is an error; a lock file for branches and `migration rebase`; identity is name plus
hash; an applied migration that changed is refused; `migration script`; the history keeps the SQL that ran; no converter
for JSON.

## The check the design stands on

> **The migrations together give the schema of the project.**

`create` replays the files, compares the result with the schema of the compiled project, and writes the difference. `status`
does the same and reports **Drift** when there is one. Nothing else is stored, so there is nothing that can disagree with the
files.

What is compared:

| Compared | How |
| --- | --- |
| Modules, entities, members | By name. Member names matter: data statements and `rename` use them |
| Table, schema and column names | As the database would have them, under the naming convention recorded in the lock |
| Type and optionality | Exactly |
| `@default`, `@generated` | By what they give the column in the database |
| `@concurrency` | As a mark of its own: it gives `DEFAULT 0` as `@default(0)` does, but data statements treat it otherwise |
| Constraints | By what they say (kind, members, expression) and by the name the database has for them, written or derived |
| Collections (`Set<T>`, …), abstract entities, scalars | Not compared: they have no column of their own, or are expanded. So neither are `@order_by` and `@key` |
| Kept things | Left out of the comparison, listed by `status` |

A derived name comes from the table, the columns and the kind, never from the order of declarations (`booking_check` for
a `@check` of the entity, `booking_total_check` for one of a member). Two constraints that would have one name and say
different things are `ORM032`, as in a schema, and one of them needs `name:`. The replay applies the same rule, so two
branches that each add an unnamed `@check` over one entity fail at `rebase` instead of giving two databases different
names. Two that differ only in name are a [rename of the constraint](#constraint-names).

**The replay lowers entities to tables as the generator does**, including what the database folds:

- a `unique` over the columns of the key adds nothing, and when a member declares the key and gives it no `name:`, the
  key takes that of the `unique`;
- two constraints of one derived name that say the same are one;
- of several `unique` over the same columns in the same order, PostgreSQL keeps one, the first that one `CREATE TABLE`
  writes (members in their order, then the entity's). The replayed schema holds all of them and the database one: the
  others are not created, not looked for by `baseline`, and removing one runs nothing. Removing the kept one while another
  stays renames it to that one's name. `create` compares them as a set, so their order in the schema changes nothing;
  `add` puts one after those that are there, and `remove @unique(…, name: "…")` says which of two is meant.

**What `create` reads.** The database-level snapshot of the generated code is not enough to write a migration: it holds
tables and columns, `@check` and defaults as SQL, and of an entity and a member little more than their names. The
snapshot also carries **the text of the project's `.goql` files** and
the naming convention, and the tool reads them with the same parser as the build. The tool builds the project with
`-p:GoodbMigrationChecks=false`, so that a `todo` or two files with one number do not stop the commands that resolve them.
A schema may be spread over several projects and packages, which the tool already adds up; they must all use the naming
convention of the lock, or it is `ORM234`.

**The replay does not see `sql`.** The rule:

- `sql` may do anything the schema cannot describe: indexes, views, triggers, functions, extensions, grants, rows, and
  tables or columns that no entity declares.
- `sql` must **not** be how the tables, columns or constraints that entities declare are changed. The tool cannot enforce
  this (it does not parse SQL). A change of that kind that needs hand-written SQL is written with [`declare`](#declare),
  which says both what the change is and how it is made.

## The language

### Grammar

```text
migration   := ["without" "transaction" ";"] { statement }

statement   := "module" Name ";"                                   # scope of the names that follow
             | "create" annotations "module" Name ";"
             | "create" annotations "entity" Name "{" { member } "}"
             | "alter" annotations "module" Name [ "{" "remove" "@schema" ";" "}" ] ";"
             | "alter" annotations "entity" Name ( ";" | "{" { change } "}" )
             | "rename" ("module" | "entity") Name "to" Name ";"
             | ("keep" | "restore" | "drop") ("module" | "entity") Name ";"
             | "declare" "{" { structural } "}" "run" "{" { sql | "todo" ";" } "}"
             | insert | update | delete                            # GoodbQL, literals only
             | sql
             | "todo" ";"

member      := annotations Name ":" Type ["?"] ["=" value] ";"
change      := "add" member
             | "alter" member
             | "restore" member
             | "rename" Name "to" Name ";"
             | "keep" Name ";"
             | "drop" Name ";"
             | "add" annotation ";"                                 # @primary, @unique, @check of the entity
             | "remove" removal ";"
             | "remove" "constraint" String ";"                     # by its name in the database

removal     := "@unique" "(" Name {"," Name} ["," "name" ":" String] ")" | "@primary" "(" Name {"," Name} ")"
             | "@check" "(" "name" ":" String ")" | "@table"
structural  := the statements that begin with create, alter, rename, keep, restore or drop
Name        := [ module "." ] identifier
value       := literal | "std::now()" | "todo"
sql         := "sql" [ "(" dialect { "," dialect } ")" ] "{" text "}"
dialect     := "postgres" | "sqlite"
```

A statement that ends in `}` takes an optional `;`. Any other ends in `;`.

`annotations`, `member` and `Type` are those of the schema and are read by **the same parser** (`removal` is the
migration's own: the schema has no removal). Collections (`Set<T>`, …), with their `@order_by` and `@key`, are not written
in migrations: they have no column, and the replay does not check the rules about them. All words (`create`, `keep`,
`to`, …) are contextual: a member may be called `keep`.

### Entities, not tables

The language says entities and members, with the annotations of the schema.

*Why*: the parser is shared; data statements compile against what the file has declared; one file serves both databases
(tables, types and names differ between them, the model does not); and `create` can compare like with like. The price is that
a table name is not visible in every statement. `migration script` shows the SQL.

```goodbql
module app;

create entity Customer {
  @primary id: Int;
  @column("e_mail") @unique email: String;
  tags: Json?;
}
```

On PostgreSQL:

```sql
CREATE SCHEMA IF NOT EXISTS "app";
CREATE TABLE IF NOT EXISTS "app"."customer" ("id" integer NOT NULL PRIMARY KEY, "e_mail" text NOT NULL, "tags" jsonb, CONSTRAINT "customer_e_mail_key" UNIQUE ("e_mail"));
```

SQLite has the table `"app.customer"`.

The SQL in this text is what the present renderers write. A migration differs in two ways: its `CREATE TABLE` has no
`IF NOT EXISTS`, and the foreign keys of a new table are added without the guard that skips one that is there. A table
that is already in a database then makes the migration fail instead of being adopted with its data.

### Modules and schemas

A `module x;` line sets the module of the names that follow, as in a schema file; `create module x;` sets it too. It may be
left out while the replayed schema has one module; `create` always writes it, so that a second module arriving through a rebase makes nothing
ambiguous. A name may also be written `app.Customer`.

```goodbql
create @schema("public") module sales;     # the database schema of the module
alter @schema("shop") module sales;        # moves its tables: ALTER TABLE … SET SCHEMA
rename module sales to commerce;           # renames the database schema, when it came from the name
rename entity app.Note to sales.Note;      # an entity that changes module
```

`rename module` is `ALTER SCHEMA … RENAME` only when nothing else is in that database schema: another module or a
`@table(…, schema: "…")` may share it, and kept tables count. Otherwise the tables move one by one.

`alter @table("tb_customer") entity Customer;` restates the `@table` of an entity and renames the table (today `create`
writes a drop and a create for a table that changes schema, which loses its rows). Its `@primary`,
`@unique` and `@check` are changed only by `add` and `remove`. An `alter entity` or `alter module` **without** `@table` or
`@schema` leaves them as they are; `alter entity E { remove @table; }` and `alter module m { remove @schema; }` go back to
the derived name.

On SQLite, which has no schemas, each of these renames tables (`ALTER TABLE "app.note" RENAME TO "sales.note"`), and
`@schema` alone changes nothing where the table name does not hold it.

### Abstract entities and custom scalars are written out

`scalar`, `abstract entity` and `extending` are **not** accepted in a migration. `create` writes each entity with all its
members and each member with its base type and constraints. A scalar and its member may each give a constraint of one kind
(`@min(0)` of the scalar, `@min(10, name: "floor")` on the member), so **in a migration a constraint annotation may be
repeated on a member**; the schema refuses that when written by hand (`ORM107`), the migration parser does not.

```goodbql
# schema                                    # migration
@min(0) scalar Money extending Decimal;     create entity Invoice {
abstract entity Audited {                     @primary id: Long;
  created_at: DateTime;                       created_at: DateTime;
}                                             @min(0) total: Decimal;
entity Invoice extending Audited {          }
  @primary id: Long;
  total: Money;
}
```

*Why*: an old file must mean the same for ever. A named scalar or base would make it depend on a declaration that changes
later, and the language would need `alter scalar` with effects on every member that uses it. The cost: changing a constraint
of a scalar writes one `alter` per member that uses it. That is what happens in the database.

### Members

```goodbql
alter entity Customer {
  add phone: String?;                          # a new column
  alter @max_length(80) phone: String?;        # restates the whole member
  add referrer: Customer?;                     # a reference is a member too
}
```

`alter` **restates the whole member**: type, optionality and every annotation of that member (`@column`, constraints,
`@default`, `@generated`, `@concurrency`), with a `@unique` or `@primary` over it alone however the schema wrote it. A
`@check` of the entity is not one of them. One left out is removed. This is how a member constraint is added or removed. It is what `create` writes and what a reader sees: the member as it now is.

| Restated difference | What runs |
| --- | --- |
| `@column` | `RENAME COLUMN`, with the constraints whose names derive from it |
| Widening type: `Byte` → `Short` → `Int` → `Long`; `Float` → `Double`; `Char` → `String`; `Int`, `Long` → `Decimal` | `ALTER COLUMN TYPE` |
| Any other type | Error `ORM243`: write it with `declare` |
| Required → optional | `DROP NOT NULL` |
| Optional → required | Fill the `NULL`s with `= value` if written, then `SET NOT NULL` |
| Constraints | Dropped and added; one that differs only in its name is [renamed](#constraint-names) |
| `@default`, `@concurrency` | [The default of the column](#values-that-the-schema-fills) is set or dropped |
| `@generated` gained or lost | Error `ORM243`: write it with `declare` |
| `@primary` | Error `ORM243`, unless only its name changes: write it with `declare`. The files cannot say whether rows or references depend on the key |

A widening of the type of a **key** also alters every column that refers to it (the tool drops those foreign keys, alters all
the columns and adds the keys again), because the type of a reference is the type of the key.

### Entity constraints

```goodbql
alter entity Invoice {
  add @unique(customer, number);
  add @check(issued_at <= due_at, name: "invoice_dates");
  remove @unique(customer, number);
  remove @check(name: "invoice_dates");
  remove constraint "invoice_old_key";     # by database name: for what the model no longer holds
}
```

`@unique` and `@primary` are found by their members, a `@check` by its name. `remove constraint "…"` means **if it is
there**: it is for constraints that may exist in some databases only; where the model holds one of that name, it leaves the
model too. `remove`, not `drop`: a constraint is a rule, not data, and removing
it destroys nothing. So `drop` stays the one word that deletes, and `create` may write `remove` as a plain statement (Q3).

### Constraint names

Changing, adding or removing `name:` on a constraint that otherwise says the same runs a rename, not a `DROP` and an
`ADD`, so nothing is checked again. That holds for a member restated by `alter`, and for a `remove` and an `add` of the
same constraint in one `alter entity` block:

```goodbql
alter entity Invoice {
  remove @check(name: "invoice_check");
  add @check(issued_at <= due_at, name: "invoice_dates");   # ALTER TABLE … RENAME CONSTRAINT …
}
```

On SQLite, which cannot rename a constraint, a `check` is dropped and added. The names of `unique`, keys and foreign keys
change nothing there: they are found by kind and columns, and the next rebuild of the table writes the new name.

### References

A reference is a member whose type is an entity; its column and foreign key follow it. As in a schema, the entity needs a
key of one member (`ORM165`, `ORM166`).

```goodbql
add reviewer: User?;                        # column "reviewer_id" and its foreign key
alter @column("author_ref") author: User;   # renames the column and the foreign key
keep reviewer;                              # column and foreign key stay; NOT NULL goes
drop reviewer;                              # foreign key and column are removed
```

### Indexes

The schema language has no indexes, so migrations have no statement for them: use `sql`. See
[`without transaction`](#without-transaction) for `CONCURRENTLY`. An index is dropped by the database with its column or
table. A future `@index` in the schema would add `add @index(…)` and `remove @index(…)`.

### Rename

`rename` keeps the data and is only ever written by a person.

```goodbql
alter entity Customer { rename mail to email; }
rename entity Customer to Client;
```

- PostgreSQL does **not** rename constraints with a column or a table (verified: after renaming `customer.mail` to
  `client.email`, the names are still `customer_mail_key` and `customer_pkey`). The tool therefore also renames every
  constraint whose name it derived, so that a later `remove` finds it. A name given with `name:` stays.
- A `rename` runs what the names in the database need, which is **nothing** when `@column` or `@table` keeps them. The
  migration still records it, because later data statements use the new name.
- A `rename` and the `alter` that restates what it renamed, written right after it (in the same block for a member, as
  the next statement for an entity), are **one change**: the database goes from the names before both to the names after
  both. So adding `@column` together with the rename runs nothing:

```goodbql
alter entity Customer {
  rename mail to email;
  alter @column("mail") @unique email: String;   # the column keeps its name: no SQL
}
```

**How this compares with the present engine.** Today a migration records the member of each column and the entity of each
table, but `create` compares columns and tables, and uses those names only to tell when one passes to another
(`SchemaDiffer.PassedOn`, and [the guide](../../docs/guides/migrations.md)). Neither assumes a rename that it cannot tell
from something else; they differ in what they can say about it.

| Between the last migration and the schema | Today | With migrations in this language |
| --- | --- | --- |
| A member renamed with the column it had (`@column`), or the same for an entity and `@table` | Nothing is written: it cannot be told from one member taking the column of one that left | `create` cannot tell either, and `keep` plus `add` cannot run on one column: `todo` and a commented `rename`. The `rename` runs no SQL |
| A member renamed, and its column with it | A column dropped and one added | `add` and `keep`, with a commented `rename`; the `rename` renames the column |
| `@column` or `@table` changed, same name | A column, or a table, dropped and one added | `alter`: `RENAME`, the data stays with its member or entity |
| Two members, or entities, exchange their columns or tables | Listed as unsupported: the rows would be read as something else | Two `alter` in one block (for tables, one after the other): renamed through a name aside, the data follows |
| A member takes the column of one that left, or of a kept one | Listed as unsupported, when the member existed | `todo`: the person decides between `rename` (the data is read as the new member) and another column |

A `rename` of a member to a name that exists, or has a kept column, is `ORM236`.

### Keep, restore, drop

`create` writes `keep` for a member, entity or module that left the schema.

`keep` of a member:

- the column and its data stay, and so do a `@unique` over it alone and its foreign key;
- a required column loses `NOT NULL`, or every new insert would fail. PostgreSQL: `ALTER COLUMN … DROP NOT NULL`. SQLite:
  the same statement, which SQLite has since 3.53.0; the library used by the provider reported 3.54.0 in a probe, and ran it
  with data in the table. No rebuild is needed;
- **every `@check` that names it, and every `@unique` over it and other members, is removed**, as part of `keep`. They are
  rules the schema can no longer state, and they can refuse new rows: `@check(phone is not null || email is not null)` would
  refuse every insert without an email once `phone` is no longer written. No data goes with them;
- the default of the column stays, so a kept member with `@default` or `@concurrency` is filled for new rows;
- **when the tool cannot**: a column of the primary key cannot be nullable (PostgreSQL: `42P16`). That is a change of key,
  which `create` writes as `declare … todo`, not as `keep`. A hand-written `keep` of a key member is error `ORM236`;
- the foreign key of a kept column or table **blocks the delete of the rows it refers to** (Q4); `create` says so in a
  comment.

`keep entity` leaves the table as it is. `keep module` leaves the database schema; its entities are each kept first.

`restore` brings a kept thing back, with its data. A required member comes back with `= value` for the rows written
meanwhile, which may hold `NULL` (or the default, when the column has one):

```goodbql
restore notes: String?;       # in an entity
restore entity Coupon;
```

`add` of a member that has the name or column of a kept one is error `ORM236`, which says to write `restore`, or `drop` and
then `add`. Silently adopting old data is the wrong default, and so is silently deleting it.

`drop` deletes: a live or a kept thing.

```goodbql
alter entity Customer { drop fax; }
drop entity Coupon;
drop module legacy;     # DROP SCHEMA, without CASCADE, after every entity of it was dropped
```

`DROP SCHEMA` without `CASCADE` fails while anything is in it (verified, `2BP01`), so an object that someone made by hand
is never taken with it. `drop entity` of a table that a kept column still refers to is `ORM236`: say first what happens to
that column (`drop` it, or `remove constraint "…"`).

`apply` and `script` still ask for `--allow-destructive` for a migration that holds a `drop`: the author of the file and the
person who applies it to production are not always the same.

`status` lists what is kept:

```text
Kept (in the database, not in the schema):
  app.Customer.notes   column "notes"   since 0003_tidy_customer
  app.Coupon           table  "app"."coupon"   since 0004_no_coupons
```

### Required members

A required member added to a table with rows has no value for them (PostgreSQL: `23502`).

```goodbql
alter entity Customer {
  add phone: String = "";                  # existing rows get "", new rows must give a value
  add code: String = todo;                 # `todo`: the file does not build or apply until a person decides
  add active: Bool;                        # no value: valid; `apply` fails if the table has rows
}
```

One value cannot fill a `@unique` member of two rows. There `create` writes the three steps: add it optional, a `todo` for
the statement that fills it, and `alter` to required.

`= value` fills the rows that exist and leaves **no default** of its own in the database: PostgreSQL adds with `DEFAULT`
and drops it; SQLite adds the column nullable, updates and sets `NOT NULL`.

A member with `@default` needs no `= value`: the default of the column fills the rows that exist, and `create` asks for
nothing. With both, the rows that exist get the value and new rows get the default. A `@concurrency` member has a default
of 0, so it needs none either. A `@unique` member is the exception, as above: one default cannot fill two rows. A default
does not fill the `NULL`s of a column that exists, so optional → required still writes `= todo`.

For a value that depends on the row, add the member as optional, fill it with `update` or `sql`, then `alter` it to required.

### Values that the schema fills

A migration says them as the schema does (029), and that is their **neutral form**: the annotation, with the literal as
written and the type of the member, or `std::now()`. No SQL is in the file or in the replayed schema.

```goodbql
module app;

create entity Order {
  @primary @generated id: Long;
  @default(std::now()) created_at: DateTime;
  @default("open") status: String;
  @concurrency version: Int;
}
```

Each database writes it when the migration is applied, with the rules that the generator has for `CREATE TABLE`
(`ColumnDefaults` and the two renderers), which move to the shared library:

| In the language | PostgreSQL | SQLite |
| --- | --- | --- |
| `@default(true)`, `@default(42)`, `@default("open")` | `DEFAULT TRUE`, `DEFAULT 42`, `DEFAULT 'open'` | the same |
| `Float`, `Double` | `DEFAULT 1.5`, `DEFAULT 0.1` | the same |
| `Char`, `Json` | `DEFAULT 'x'`, `DEFAULT '[1]'` | the same |
| `Decimal`, `Uuid` | `DEFAULT '1.50'`, `DEFAULT '0F8FAD5B-…'` (upper case) | the same |
| `DateTime` | `DEFAULT TIMESTAMP WITH TIME ZONE '2024-01-31 13:45:00.000000+00'` | `DEFAULT '2024-01-31 13:45:00.000000'` |
| `LocalDateTime` | `DEFAULT TIMESTAMP '2024-01-31 13:45:00.000000'` | `DEFAULT '2024-01-31 13:45:00.000000'` |
| `Date`, `Time` | `DEFAULT DATE '2024-01-31'`, `DEFAULT TIME '13:45:00'` | `DEFAULT '2024-01-31'`, `DEFAULT '13:45:00'` |
| `std::now()` | `DEFAULT now()` | `DEFAULT (strftime('%Y-%m-%d %H:%M:%f000', 'now'))` |
| `@concurrency` | `DEFAULT 0` | `DEFAULT 0` |
| `@generated` | `GENERATED ALWAYS AS IDENTITY` | `PRIMARY KEY AUTOINCREMENT` |

Two defaults are the same when they give the same SQL: `"13:45"` and `"13:45:00"`, or one instant written with two
offsets, are no change.

**Changes.** A default set, changed or removed destroys nothing: `ALTER COLUMN … SET DEFAULT` or `DROP DEFAULT` on
PostgreSQL. SQLite can alter no default, and adds a column with `std::now()` only to an empty table, which the tool cannot
know from the files: both are [rebuilds](#sqlite). `@generated` on a table that exists is written with `declare`, as the
present engine refuses it.

**Snapshots.** The snapshot of the generated code carries the `.goql` text, so the tool reads the neutral form from there.
`ColumnSnapshot.Default`, which holds the text PostgreSQL reads (`now()`, `DATE '…'`), stays as long as the JSON engine
does and goes with it; nothing parses that text back. So existing snapshots are read like this:

- those inside JSON artifacts are not read: there is no converter;
- an assembly built before this feature carries no `.goql` text, and the tool refuses it by name and says to build it with
  the version of the tool (possible with `--no-build`, or a package built earlier).

### `sql`

`sql { … }` runs on every database; `sql(postgres) { … }` and `sql(postgres, sqlite) { … }` only on those named. The others
skip it and `apply` says so:

```text
0005_search: sql(postgres) block at line 3 skipped on SQLite.
```

The body is sent as it is, inside the transaction of the migration. It may hold several statements. It may not hold
`BEGIN`, `COMMIT`, `ROLLBACK` or `SAVEPOINT` as a statement of its own (`ORM238`). Nothing is substituted in it.

**Where the body ends.** At the `}` that matches the opening `{`, counting braces **outside** of the things that the named
databases read as one piece:

| Skipped | `postgres` | `sqlite` |
| --- | --- | --- |
| `'…'` with `''` | yes | yes |
| `E'…'` with backslash escapes | yes | no |
| `"…"` with `""` | yes | yes |
| `` `…` `` and `[…]` | no | yes |
| `$$…$$`, `$tag$…$tag$` (not right after an identifier character; `$1` is not one) | yes | no |
| `-- …` to the end of the line | yes | yes |
| `/* … */` | nests | does not nest |

A block for several databases (or for all) is read once with the rules of each. **If they disagree about where it ends, it is
error `ORM238`**, and the author writes one block per database. So `sql { SELECT '}'; }` is fine and needs no thought, and
`sql { SELECT $$ } $$; }` is refused instead of being cut in the wrong place for one of them.

```goodbql
sql(postgres) {
  DO $$ BEGIN RAISE NOTICE '}'; END $$;   -- braces and quotes inside a dollar quote do not count
}
```

PostgreSQL bodies are read with `standard_conforming_strings` on; `apply` and `script` set it. An unterminated string,
comment or dollar quote is `ORM238` at the line where it starts.

### `declare`

For a change the tool cannot write, and for one already made by hand:

```goodbql
declare {
  alter entity Customer { alter @primary id: Uuid; }
} run {
  sql(postgres) { … the person's statements … }
  sql(sqlite)   { … }
}
```

- The statements in `declare` change the **replayed schema** and make no SQL.
- The blocks in `run` are what runs instead.
- A database that no block names is refused (`ORM243`): otherwise a new database there would silently lack the change.
- `run {}`, empty, says on purpose that **nothing runs anywhere** (a change that no database of this project needs, such as
  one already made by hand in every database there will ever be).

*Why a pair*: a declaration without SQL would be forgotten by every database created later; SQL without a declaration would
leave `status` in drift for ever. One statement holds both, so the pending change is not lost either: until it is written, it
stays as drift; once written, it is in the files.

**"I made this change by hand in production."** Write `declare` with the SQL that *other* databases need, then tell the one
that already has it:

```bash
goodb migration mark change_customer_key --applied --connection "$PRODUCTION"
```

`mark` records the migration with `how = marked` and no SQL. It verifies nothing and says so.

### `todo`

`todo;` as a statement, or `= todo` as a value, is what `create` writes where it cannot know. The model change around it
still counts for the replay. The build, `apply` and `script` refuse the file (`ORM237`) until it is replaced.

### `without transaction`

Every migration runs in one transaction, with its history row. PostgreSQL refuses some statements there
(`CREATE INDEX CONCURRENTLY`: `25001`). Such a migration says so first:

```goodbql
without transaction;

sql(postgres) { DROP INDEX CONCURRENTLY IF EXISTS app.customer_email_idx; }
sql(postgres) { CREATE INDEX CONCURRENTLY customer_email_idx ON app.customer (email); }
```

- It holds `sql` blocks only, **one statement in each** (`ORM247`): PostgreSQL runs several statements sent together as one
  implicit transaction.
- The database lock is one of a session (`pg_advisory_lock`) for the whole file: the lock used elsewhere lasts as long as a
  transaction, and two processes would otherwise run the file at once.
- Its history row is written after the last one. If a statement fails, the earlier ones stay, and the next `apply` runs the
  file from the top, so each statement has to bear running twice. A failed `CONCURRENTLY` build leaves an invalid index,
  which `IF NOT EXISTS` would accept: hence the drop before the create.
- Structural statements stay transactional, so a failure never leaves half of a model change behind.

`ALTER TYPE … ADD VALUE` runs in a transaction, but the new value cannot be used before it commits (`55P04`): use it in the
next migration.

### Data statements

`insert`, `update` and `delete` are those of a mutation, with literals and `std::now()`, without parameters, `with` or
`returning`.

```goodbql
insert Role r { r.id = 1, r.name = "admin" }
update Customer c where c.phone is null set { c.phone = "" }
delete Role r where r.name == "guest";
```

- They are compiled against the replayed schema **at that line**: a later rename does not break an old file.
- `update` and `delete` need a `where`, as mutations do.
- A `delete` of rows is data lost, but it is not a `drop`: it is written by a person, deliberately, and needs no
  `--allow-destructive`. `create` never writes one.
- What the schema fills is filled as in a mutation: an `insert` writes the `@default` of a member it leaves out and 0
  to a `@concurrency` member, an `update` adds 1 to it, and a `@generated` or `@concurrency` member is assigned only in
  an `insert`, with `overwrite` (`ORM158`, `ORM159`).
- **A limit of today.** A `where` takes no literal of a `Date`, `Time`, `DateTime`, `LocalDateTime` or `Uuid`
  (`ORM065`, which says to pass a parameter) and no `std::now()`, and a data statement has no parameter. The data phase
  has to lift this first, or "delete the sessions that ended before a date" stays `sql`.
- The literals are written into the SQL, in the form each database stores (an upper-case `Uuid` on SQLite, the fixed
  `DateTime` text). A test must show that a row written by a migration is found by a query that binds the same value.

This is the **second phase**. Until it exists, `sql` does the job, and these words are error `ORM230` with that advice.

### Order

Statements run **as written**. What the tool generates for one statement it orders itself (constraints removed before their
column, keys renamed aside when two exchange names).

Besides what is said about [renames](#rename) and [constraint names](#constraint-names), the one exception is
**foreign keys**: those that `create` and `add` bring are added after the structural statements around them, before the
next `sql` or data statement or at the end of the file, as the present renderer does. So two entities that refer to each
other can be created in any order:

```goodbql
create entity Team { @primary id: Int; lead: User?; }
create entity User { @primary id: Int; team: Team; }
# CREATE TABLE team; CREATE TABLE user; ADD team_lead_id_fkey; ADD user_team_id_fkey
```

The model must be complete for every entity a data statement touches, and at the end of the file (`ORM236`).

## What `create` writes

| Change in the schema | Written | Form |
| --- | --- | --- |
| New module, entity, optional member or reference | As it is | `create …`, `add x: T?;` |
| Required → optional; wider type; looser constraint | As it is | `alter x: T?;` |
| Constraint removed | As it is | `alter` of the member, or `remove @…;` |
| Member, entity or module gone | As it is, **as `keep`** | `keep x;` plus `// drop x;` |
| Kept member back, optional, same type | As it is, commented warning | `restore x: T?;` |
| Kept member back, required | With `= todo` | `restore x: T = todo;` |
| Kept entity or module back | As it is, commented warning | `restore entity E;`, then `alter` for what differs |
| Kept member back with a type that does not widen | **Cannot write** | `declare` skeleton |
| `@column`, `@table`, `@schema` changed (same member or entity name) | As it is | `alter …` (renames in the database) |
| `@unique`, `@check`, a narrower bound | With a warning comment | it may fail on existing rows |
| One name gone and one added of the same type | `add` and `keep`, with a commented suggestion | `// rename mail to email;` |
| The same, when both use **one column** (`@column`) | `todo` and a commented `rename` | `add` and `keep` of one column cannot run |
| Required member without `@default` added to an entity that exists; optional → required | With `= todo` | the value for existing rows |
| Required member with `@default`, or `@concurrency`, and no `@unique` or `@primary`, added to an entity that exists | As it is | `add` |
| `@default` or `@concurrency` added, changed, removed | As it is | `alter` of the member |
| `@generated` added or removed on a member that exists | **Cannot write**: `declare` skeleton | |
| Only the `name:` of a constraint changed | As it is | `alter` of the member, or `remove` and `add` in one block |
| One entity gone and one added over the same table | `todo` and a commented `rename` | `rename entity A to B;` |
| A member over the column of another that left | `todo` | `rename`, or another column |
| New `@unique` required member on an entity that exists | With `todo` | add optional, fill, require |
| Type that does not widen; key added, removed or changed | **Cannot write**: `declare` skeleton with `todo` | every statement that depends on it is **inside** the same `declare` |
| Text of `sql`, data statements, indexes | Never | a person writes them |

The skeleton, for a key that changed type:

```goodbql
# create cannot write this change. Replace `todo` by the SQL of each database, or leave `run {}`
# if every database already has it (see `migration mark`).
declare {
  alter entity Customer { alter @primary id: Uuid; }
  alter entity Order    { alter customer: Customer; }      # depends on the key
} run {
  todo;
}
```

A new entity whose table is that of a kept one is `ORM236`.

## Warnings and errors over existing rows

A constraint or a required column over rows that do not satisfy it fails in the database (`23502`, `23503`, `23505`,
`23514`). `create` cannot know what rows there are, so it marks each such statement with a comment. `apply` turns the failure
into `ORM244`, with the query that lists the rows, as it does for foreign keys today. The migration is rolled back whole.

## Files, numbers, lock

`migrations/NNNN_name.goqm`: at least four digits, then a name of `a-z`, `0-9`, `_`. No header. The numbers are 1, 2, 3…
without a gap; a name appears once, ignoring case. Either mistake is an error of the build, `status`, `apply`, `script` and
`create`.

The **hash** is SHA-256 of the bytes of the file, after removing a byte order mark and writing line ends as LF (so that a
checkout on another system has the same hash). Comments count. A hash of the tokens would let comments change, but would tie
the identity of an old file to the lexer of the day.

`migrations/migrations.lock` has one header and one line per migration, in order:

```text
goodb-migrations 1 naming=snake_case
create_shop sha256:3f9a… 1
add_email sha256:b41c… 1
```

The header gives the version of the lock file; each line ends with the version of the language its file was written in.

- `create` appends a line. Two branches that each append give a Git conflict there (checked with two branches, and also for
  an edit of the last line against an append). No `merge=union` for this file.
- `naming=` is the `GoodbNamingConvention` of the project when the first migration was written. All derived names come from
  it at replay. A project that changes convention gets `ORM234` and has to say how (Q9).
- The lines must name the files, in the same order (`ORM234`).
- A **hash** that is stale is a warning (`ORM235`), not an error: a migration that was not applied may be edited freely, and
  `create` itself writes lines that people then edit. `goodb migration lock` rewrites the hashes. What protects an **applied**
  migration is the hash in the history of the database.

### Rebase

```bash
git merge main            # or git rebase main: conflict in migrations.lock
goodb migration rebase --onto main
```

`rebase` reads the lock of `main` from Git, takes as "mine" every file it does not list, numbers those after the others,
replays everything (it reads no schema and builds nothing), and only then renames the files and writes the lock. If the replay fails it names both files and the
lines, and **changes nothing**:

```text
ORM236 migrations/0002_add_mobile.goqm(4): Customer.phone already exists; 0002_add_phone added it at line 5.
Nothing was changed. Edit one of the two files and run rebase again.
```

`--onto` defaults to the default branch of `origin`. Without Git: `rebase --move add_mobile`. After a rebase `create` shows
whatever the merged schema still differs in.

Two migrations with the **same name** from two branches are either one path (Git reports an add/add conflict) or two numbers
(`ORM233`). Rename the one that is not yet in `main`.

## History of a database

`goodb_migration_history`:

| Column | |
| --- | --- |
| `name` | Primary key |
| `hash` | Of the file |
| `position` | The order in which this database got it |
| `applied_at`, `tool_version` | |
| `how` | `apply`, `script`, `baseline` or `marked` |
| `sql` | The SQL that ran, as sent (empty for `baseline` and `marked`) |

The number is never stored: a developer who applied `0002_add_email` and then rebased does not run it again as `0003`.

- Applied name with another hash: refused (`ORM240`).
- Applied name that no file has: refused (`ORM241`). If a file has the same hash under another name, the message says it was
  renamed and what to run (`mark old --forget`, `mark new --applied`).
- **Order.** After a rebase, this database may have `add_email` already and get `add_phone` (now before it) later. The
  replay checked file order, not this one. So `apply` first replays in **this database's order** (history by position, then
  pending) and refuses with `ORM242` if that fails or ends in another schema than file order. Data statements and `sql` that run in
  another order than the files are reported as a warning, since the replay does not see what they do. The remedy for a development database is to create it again.

## Commands

| Command | Does | Needs |
| --- | --- | --- |
| `migration create [--name n]` | Writes the next file and the lock line | Project |
| `migration apply` | Runs what is pending | Database |
| `migration status [--check]` | `UpToDate`, or each of `Pending`, `Drift`, `Diverged` that holds; lists kept | Database for pending and diverged; project for drift |
| `migration script --provider p [--from n] [--to n]` | SQL for one database | Files only |
| `migration rebase [--onto ref]` | Renumbers after another branch | Files, Git |
| `migration lock` | Rewrites the hashes of the lock | Files |
| `migration baseline [--through n]` | Records as applied, for a database that has its tables | Database |
| `migration mark n --applied \| --forget` | Records, or forgets, one migration without running it | Database |

`dry-run` is replaced by `script`.

`status` only reads. It never takes the database lock and creates no table: a database without a history table has
nothing applied. So it answers while an `apply` runs, reporting what is committed. (The present `status` already reads
without the lock when the history table is there; without one it creates it, and waits for the lock.)

A migration that fails is named: file, line, the SQL, the message of the database, and what was applied before it
(`ORM244` for rows that refuse, `ORM251` otherwise). Without a transaction, also which statements of that file ran.

`status` without a connection reports drift and the state of the files, which is what CI needs. It ends with 1 when
`Diverged`, and with `--check` also when `Pending` or `Drift`. A CI job therefore runs
`goodb migration status --check`.

### `script`

For those who apply with another tool. `status` then works. The script creates the history table if it is not there, and has
one block per migration:

```sql
-- 0002_add_email  sha256:b41c…
BEGIN;
DO $goodb$ BEGIN IF NOT EXISTS (SELECT 1 FROM "goodb_migration_history" WHERE "name" = 'create_shop')
  THEN RAISE EXCEPTION 'create_shop has to be applied first'; END IF; END $goodb$;
INSERT INTO "goodb_migration_history" (…) VALUES ('add_email', 'sha256:b41c…', …, 'script', '…');
ALTER TABLE "app"."customer" ADD COLUMN "email" text;
COMMIT;
```

The guard and the insert come **first**. Without the migration before it, or run a second time, the block fails at once, the
transaction is aborted and nothing else in it takes effect, even in a tool that goes on after an error.

SQLite does not abort a transaction that way, so its script says in a header that it must be run with `sqlite3 -bail`. It also
says when it needs the collation `goodb_decimal`, which the Goodb provider registers and the plain `sqlite3` shell does not
have: a `Decimal` column fails there, and `-bail` stops. A migration `without transaction` is written without `BEGIN`, with
its insert last. A script cannot look into a database, so it cannot write a SQLite table rebuild (below).

## SQLite

`apply` supports SQLite in this feature. The library the provider ships has `ADD COLUMN`, `DROP COLUMN` with restrictions,
`RENAME`, `SET`/`DROP NOT NULL` and `ADD`/`DROP CONSTRAINT` for checks. It cannot add or remove a primary key, `unique` or
foreign key of an existing column, change a type, or drop a column that one of those names. A new optional reference needs
no rebuild (`ADD COLUMN … REFERENCES`).

**The tool rebuilds the table** for those, by the
[twelve steps](https://www.sqlite.org/lang_altertable.html#otheralter): foreign keys off **before** the transaction (the
pragma does nothing inside one), new table, copy, drop, rename, `foreign_key_check`, commit, foreign keys on.

*Why not refuse*: a removed `@unique` or an added reference would stop every SQLite user, who would then write the twelve
steps by hand. *Why with care*: in a probe, dropping a referenced table with foreign keys on **deleted the rows** of a child
with `ON DELETE CASCADE`, and `defer_foreign_keys` made the commit fail. Guards:

- the names of `unique`, keys and foreign keys are not compared: SQLite may hold an earlier one;
- before rebuilding, the real table is compared with the replayed schema: its columns with their types, defaults and
  collations, and the constraints in its `CREATE TABLE` text. Anything the files do not know means refuse (`ORM249`),
  because the rebuild would lose it;
- indexes and triggers of the table are read from `sqlite_schema` and created again; one that cannot be (it names a dropped
  column), or a view over the table, means refuse (`ORM249`) and roll back;
- foreign keys are turned on again in all cases;
- `script` refuses a migration that needs a rebuild (`ORM243`): a script cannot know the indexes and triggers (Q6).

## `baseline`

For a database that already has its tables: records the migrations up to `--through` (default: the first) as applied, without
running them, on either database. It refuses when the history is not empty or when a table or column of the **replayed
schema at that point** is missing; lists constraints it does not find by name; does not compare types; and says that data
and `sql` statements in those files did not run. A `unique` that the database folded into another is
[not looked for](#the-check-the-design-stands-on).

**Names from older versions of Goodb.** A database may hold a key or `unique` under another name than the files derive.
PostgreSQL SQL therefore looks a constraint up **by name, and a primary key, `unique` or foreign key also by kind and
columns** (as the key is today). A `check` has only its name: rename it once, with
`sql(postgres) { ALTER TABLE … RENAME CONSTRAINT … }`, to the name the files derive. Two `unique`
constraints over the same columns, left by an earlier version, are both removed when the files have none left, except one a
foreign key depends on. When the files remove one of two, the kept one is renamed only if the other name is not there;
otherwise only the removed one is dropped.

## The version of the language

Each line of the lock ends with the version of the language of its file, 1 today. A file keeps its number for ever, and is
read by the rules of that number. Rules that keep the language small and old files working:

1. The language **only grows**. A statement or word never changes meaning and is never removed.
2. **Derivation of names** (constraints, columns, shortening at 63 bytes) is part of the version of the file. Golden tests
   over a fixture directory fail when a change of the generator would give an old file other names.
3. A tool that meets a higher number, or a statement it does not know, refuses (`ORM248`) and says to update.
4. No variables, conditions, loops, imports or macros. Whatever needs them is `sql`.
5. A new word must be something the replay needs to understand. If it only runs, it is `sql`.

## Errors

Numbers from `ORM230`; every number up to `ORM229` is taken or reserved. Errors of the schema that the replay finds
keep their number (`ORM032` for two constraints of one name).

**Every error about a file names it, with the line and column.** A file that the parser cannot read (`{}`, for one) is
`ORM230` at its first such place; a lock file that cannot be read is `ORM234`.

| Code | When | Build | Example |
| --- | --- | --- | --- |
| `ORM230` | Syntax | yes | `0003_x.goqm(2,3): expected 'add', 'alter', 'keep', … but found 'delte'.` |
| `ORM231` | Two files with one number | yes | `0002_add_email and 0002_add_phone both have number 2. Run 'goodb migration rebase'.` |
| `ORM232` | Gap | yes | `There is no migration 3: 0002_add_email is followed by 0004_tidy.` |
| `ORM233` | Name twice | yes | `0002_add_phone and 0003_add_phone have one name. Rename the one that is not applied.` |
| `ORM234` | Lock and directory disagree | yes | `migrations.lock does not list 0003_tidy. Run 'goodb migration rebase' or 'lock'.` |
| `ORM235` | Stale hash (warning) | warning | `0003_tidy changed since its line was written. Run 'goodb migration lock'.` |
| `ORM236` | Statement does not fit the schema at that point | yes | `0004_x.goqm(3): Customer has no member 'fax'; 0002_add_email dropped it at line 6.` |
| `ORM237` | `todo` left | yes | `0005_key.goqm(7): write what this has to do, in place of 'todo'.` |
| `ORM238` | `sql` block: no end, databases disagree, or transaction statement | yes | `0005_x.goqm(2): postgres and sqlite read this block to different ends. Write sql(postgres) and sql(sqlite).` |
| `ORM239` | Data statement does not compile (same checks as a mutation) | yes | `0006_x.goqm(4): 'c.phone' is a String; 3 is not.` |
| `ORM240` | Applied migration changed | tool | `add_email was applied with another content. Restore the file; write a new migration for the change.` |
| `ORM241` | Applied migration without a file | tool | `The database has 'add_fax', which no file has: it is ahead of this directory.` |
| `ORM242` | This database's order does not replay | tool | `This database has add_email before add_phone, and in that order 'add_phone' adds a column that exists. Create the database again.` |
| `ORM243` | No SQL for this database | tool | `0005_key: 'declare' has nothing to run on sqlite.` |
| `ORM244` | Existing rows refuse | tool | `0003_x was not applied: "app"."customer" has rows with no "phone". SELECT * FROM … WHERE "phone" IS NULL;` |
| `ORM245` | `drop` without `--allow-destructive` | tool | `0004_x drops column "fax". Run again with --allow-destructive.` |
| `ORM246` | History of an older shape | tool | `goodb_migration_history is that of an earlier version. Drop it and run 'migration baseline'.` |
| `ORM247` | `without transaction` rules | yes | `0007_idx.goqm(3): one statement in each sql block of a migration without a transaction.` |
| `ORM248` | Newer language | yes | `These migrations need goodb-migrations 2; this is 1. Update Goodb.` |
| `ORM249` | SQLite rebuild refused | tool | `"app.customer" has a column "legacy_ref" that no migration declares; rebuilding would lose it.` |
| `ORM250` | `baseline` refused | tool | `add_email is already recorded: a baseline is for a database without history.` |
| `ORM251` | A statement failed when applied, for a reason no other code names | tool | `0003_x was not applied: 0003_x.goqm(4) failed with 23505, could not create unique index "item_code_key". SQL: ALTER TABLE … Applied before it: 0002_y.` |

**The build** reads the migrations when the project lists them, as it does schemas:
`<AdditionalFiles Include="migrations/*.goqm;migrations/migrations.lock" />`. It reports what the files alone can show (the
"yes" rows). A project that uses the packages (032) lists nothing: the build targets of `Goodb.SourceGeneration` add
`migrations/*.goqm` and the lock, as they add `**/*.goql`. It does **not** fail because the schema differs from the replay: that is the normal state between editing a
schema and running `create`. For CI, `goodb migration status` reports drift.

## Editors

`.goqm` joins the grammars of `tooling/grammar` (tree-sitter first, then TextMate), the VS Code extension and Zed:
statement words, annotations and types as in schemas, and the body of `sql` highlighted as SQL (a tree-sitter injection, an
embedded scope in TextMate). Highlighting of the end of a `sql` body may be approximate; the compiler is what decides.
`.gitattributes` maps `*.goqm` as it maps `*.goql`.

## Stories

### 1. A first migration, and a second

Ana has this schema:

```goodbql
module shop;

entity Customer {
  @primary id: Int;
  @unique mail: String;
  notes: String?;
  fax: String?;
}
```

`goodb migration create --name create_shop` writes `migrations/0001_create_shop.goqm` and the lock:

```goodbql
create module shop;

create entity Customer {
  @primary id: Int;
  @unique mail: String;
  notes: String?;
  fax: String?;
}
```

`goodb migration apply` creates the schema, the table and the history, and records `create_shop` with that SQL.

A week later `notes` and `fax` leave the schema, and `phone: String;` and `Order` arrive. `create` writes
`0002_orders.goqm`:

```goodbql
module shop;

create entity Order {
  @primary id: Int;
  customer: Customer;
}

alter entity Customer {
  // Existing rows need a value, or make it optional: `phone: String?`.
  add phone: String = todo;
  keep notes;          // drop notes;
  keep fax;            // drop fax;
}
```

(Had the schema said `@default("") phone: String;`, `create` would have written `add @default("") phone: String;`, with
nothing to decide.)

The build fails on `todo` (`ORM237`). Ana writes `""`, decides that the fax numbers are rubbish and uncomments
`drop fax;` in place of `keep fax;`. The build warns that the lock is stale; `goodb migration lock` fixes it.
`apply --allow-destructive` runs:

```sql
CREATE TABLE IF NOT EXISTS "shop"."order" ("id" integer NOT NULL PRIMARY KEY, "customer_id" integer NOT NULL);
ALTER TABLE "shop"."customer" ADD COLUMN "phone" text NOT NULL DEFAULT '';
ALTER TABLE "shop"."customer" ALTER COLUMN "phone" DROP DEFAULT;
ALTER TABLE "shop"."customer" DROP COLUMN "fax";
DO $goodb$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'order_customer_id_fkey' AND conrelid = '"shop"."order"'::regclass) THEN ALTER TABLE "shop"."order" ADD CONSTRAINT "order_customer_id_fkey" FOREIGN KEY ("customer_id") REFERENCES "shop"."customer" ("id"); END IF; END $goodb$;
```

(A migration writes the first and last statements without `IF NOT EXISTS` and without the guard.)

(`notes` was already optional, so `keep notes` runs nothing.) `status` answers `UpToDate` and lists `notes` as kept.

### 2. A rename with data moved

Bruno renames `mail` to `email` and moves the free-text `notes` into an entity `Note`. `create` cannot know either, and writes:

```goodbql
module shop;

create entity Note {
  @primary id: Int;
  customer: Customer;
  text: String;
}

alter entity Customer {
  // Is `email` the old `mail`? Then replace this block and what follows with:  rename mail to email;
  // One value cannot fill a unique member: fill it, then require it.
  add @unique email: String?;
  keep mail;
}

todo;

alter entity Customer { alter @unique email: String; }
```

(`notes` is kept already, so it is not mentioned again.) Bruno edits:

```goodbql
module shop;

create entity Note {
  @primary id: Int;
  customer: Customer;
  text: String;
}

alter entity Customer {
  rename mail to email;
}

sql(postgres) {
  INSERT INTO shop.note (id, customer_id, text)
  SELECT id, id, notes FROM shop.customer WHERE notes IS NOT NULL;
}
sql(sqlite) {
  INSERT INTO "shop.note" (id, customer_id, text)
  SELECT id, id, notes FROM "shop.customer" WHERE notes IS NOT NULL;
}
```

`apply` renames the column and its constraint (`customer_mail_key` → `customer_email_key`) and copies the text, in one
transaction. The `notes` column is still there. Two weeks later, when nothing has been missed, Bruno writes
`0004_drop_notes.goqm` by hand:

```goodbql
module shop;
alter entity Customer { drop notes; }
```

and applies it with `--allow-destructive`. (Story 1 ends at `0002`, this one adds `0003` and `0004`.)

### 3. Two branches that meet

`main` is at `0004_drop_notes`. Carla and Davi each start a branch there and run `create`:

```goodbql
# Carla: migrations/0005_add_mobile.goqm        # Davi: migrations/0005_add_nickname.goqm
module shop;                                    module shop;
alter entity Customer { add mobile: String?; }  alter entity Customer { add nickname: String?; }
```

Carla merges first. Davi applied his own on his database, then runs `git merge main`:

```text
CONFLICT (content): Merge conflict in migrations/migrations.lock
```

```text
$ goodb migration rebase --onto main
0005_add_nickname is now 0006_add_nickname.
migrations.lock was written again. 6 migrations replay. Run 'goodb migration status' to compare them with the schema.
```

On Davi's database `status` says `Pending: add_mobile`. `add_nickname` is recorded by name, so it does not run again.
`apply` checks that "nickname, then mobile" replays to the same schema, and runs `add_mobile`. Production, which has
neither, gets `add_mobile` then `add_nickname`.

Had both added `phone`, `rebase` would have stopped with `ORM236`, named the two files and lines, and changed nothing.

## What stays of `Goodb.Migrations`

| Piece today | Fate |
| --- | --- |
| `SchemaDiffer` | **Replaced**: it compares database snapshots and returns operations. The new comparison is between two models and returns **statements**. Its rules (order of drops, names that change hands, `PassedOn`) move there and into SQL generation |
| `DeclaredConstraints`, `PostgreSqlNames`, `QualifiedTableName` | **Move** into the lowering of the model |
| Neutral operations (`MigrationOperation`) | **Stay**, moved from `Abstractions` into `Goodb.Migrations` as internal types, as the step between a statement and SQL. `SetDefault` and `RenameConstraint` exist. New: alter column, rename table and column, set schema, drop schema, fill, raw SQL, data. Their JSON attributes go |
| DDL renderers (PostgreSQL, SQLite) | **Stay**, extended; the SQLite rebuild is new. Their type maps and constraint rendering merge with the generator's, which they copy today |
| A changed primary key | Generated today (`DROP` and `ADD`); becomes `declare` |
| `MigrationRunner` | **Stays** in shape (refuse, lock, one transaction per migration, report what was applied), rewritten around names |
| Database lock (`LockSchemaAsync`) | **Stays** |
| Baseline and `PostgreSqlCatalog` | **Stay**, extended (`--through`, SQLite) |
| Foreign-key orphan message | **Stays**, one case of `ORM244` |
| `MigrationArtifact`, `MigrationJson`, `MigrationChain` (parent hash, post snapshot) | **Removed**, no converter |
| `goodb_migration_history` | New shape |
| `IMigrationStore` (nothing implements it) and `MigrationRecord` (the history reads it) in `Abstractions` | Removed |
| `SchemaSnapshot` in generated code | **Stays**, and gains the text of the `.goql` files and the naming convention, so that the compiled project can be compared with the replay |

`goodb migration create` in `main` writes JSON artifacts, and the [guide](../../docs/guides/migrations.md) walks a reader
through two of them. The owner's decision is that there are none to keep. A database made from them is taken over by
`baseline` (`ORM246` says so).

## What the present engine does badly

| Today | Answered by |
| --- | --- |
| A change made by hand leaves `status` in `Drift` for ever | [`declare`](#declare) with `run {}`, or with SQL and `migration mark`; a column that passes to another member by [`rename`](#rename) or a `todo` |
| `status` waits, without a limit, for the schema lock during an `apply` (in `main`, only while there is no history table) | `status` only reads: [Commands](#commands) |
| An `apply` that fails does not say which migration failed (except for orphaned foreign keys) | `ORM251`, and `ORM244` |
| A file with `{}` gives `Value cannot be null` without its name | [Every error about a file names it](#errors) |
| A changed `name:` of an unchanged `unique` or `check` is a `DROP` and an `ADD` | [Constraint names](#constraint-names) |
| A `unique` that PostgreSQL folded shows as not found by `baseline` | The lowering of [the check](#the-check-the-design-stands-on) |

## The others, and where Goodb differs

From their documentation, read on 2026-12-25. "—" means the pages read do not say.

| | Gel | EF Core 11 | Atlas | DbUp | NHibernate | Goodb (this spec) | Why Goodb differs |
| --- | --- | --- | --- | --- | --- | --- | --- |
| A migration is | DDL in EdgeQL | C# | SQL | SQL or C# | none (`SchemaUpdate`) | entity statements, data, SQL | One file for two databases, readable |
| Current state from | the server runs them | a model snapshot file | replay on a dev database | — | the live database | replay in memory | Nothing to store or to run a database for |
| Identity | hash of content, chain (`onto`) | id with timestamp | version | — | none | name + hash | Survives renumbering |
| Two branches | `branch rebase`; files — | `LastMigrationId` gives a Git conflict | `atlas.sum` gives a Git conflict; `migrate rebase` | — | n/a | lock file conflict; `rebase` replays | As EF and Atlas, plus the replay names the two that do not fit |
| Rename | asks interactively | scaffolds drop + add; edit by hand | `incompatible` lint flags it | hand-written | adds a new column, keeps the old | commented suggestion | No prompts: the file is the review |
| Removal | asks; proposes drop | drops, with a warning | drops; lint fails | hand-written | **never drops** | `keep`; `drop` only by a person | The owner's rule. Unlike `SchemaUpdate`, what stays is listed and loses `NOT NULL` |
| Required column, rows | asks for `fill_expr` | scaffolds a default value | lint warns | hand-written | adds without `NOT NULL` if no default | `= todo` | No invented value |
| Hand-written change | statements in the file; `extract` | `migrationBuilder.Sql` | `migrate new` + `hash` | the normal case | — | `sql`; `declare` for structure | The replay must still know the result |
| Recorded as applied without running | — | — | `migrate set`, `--baseline` | `MarkAsExecuted` | — | `baseline`, `mark` | |
| Transactions | — | per migration, `suppressTransaction` | per file, `txmode none` | **none by default** | — | per migration; `without transaction` | |
| SQLite changes | n/a | rebuilds | — | hand-written | — | rebuilds, with guards | |
| Script for another tool | — | `migrations script` | the files are SQL | — | `SchemaExport` (create) | `script`, with history rows | |
| Stores what ran | the migration `script` | ids | applied statements | journal | nothing | the SQL | Another version may write it differently |

Sources: [Gel](https://docs.geldata.com/reference/datamodel/migrations),
[EF Core teams](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/teams),
[EF Core managing](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/managing),
[Atlas integrity](https://atlasgo.io/concepts/migration-directory-integrity),
[Atlas lint](https://atlasgo.io/lint/analyzers),
[DbUp](https://dbup.readthedocs.io/en/latest/usage/),
[NHibernate toolset](https://nhibernate.info/doc/nhibernate-reference/toolsetguide.html). The NHibernate reference documents
only `SchemaExport`; what `SchemaUpdate` does was read from
[`Table.SqlAlterStrings`](https://github.com/nhibernate/nhibernate-core/blob/master/src/NHibernate/Mapping/Table.cs).

## The questions left by the last migration work

| Question | Answer here |
| --- | --- |
| Required column or stronger constraint over rows: `23502`/`23514`/`23505` without warning | `= todo`, a comment on each such statement, `ORM244` with the query |
| Module gone leaves an empty database schema | `keep module`; `drop module` by a person, without `CASCADE` |
| A change only a person can write, with dependents that fail (`42804`) | `declare` holds the change **and** its dependents; a wider key type the tool does itself |
| "I made this change by hand" | `declare` + `mark`; `run {}` when no database needs it |
| Keys and `unique` named by an older version | Looked up by kind and columns; `check` by name only |

## Requirements

- **FR-001** Migrations MUST be `.goqm` files in the grammar above, sharing the schema's lexer and member parser.
- **FR-002** Replaying a directory MUST need no database, no compiled project and no network.
- **FR-003** `create` MUST compare as in [the check](#the-check-the-design-stands-on), and a second `create` right after MUST write nothing.
- **FR-004** No SQL that deletes a column, table or schema may come from anything but `drop`; a SQLite rebuild MUST keep every column, index and trigger, or refuse.
- **FR-005** A kept required column MUST lose `NOT NULL`; `status` MUST list what is kept.
- **FR-006** `create` MUST write `drop` and `rename` only in comments.
- **FR-007** Each migration MUST run in one transaction with its history row, unless it says `without transaction`.
- **FR-008** History identity MUST be name and hash; order per database MUST be checked before applying.
- **FR-009** An old directory MUST give the same SQL-visible names with every later version of the tool.
- **FR-010** `apply` MUST work on PostgreSQL and SQLite; behaviour MUST be proved on both real databases, including: the migrations applied to an empty database give the same catalog as `EnsureCreated` of the same schema (but for column order, kept objects and, on SQLite, the names of `unique`, keys and foreign keys).
- **FR-011** Generated code MUST stay AOT-clean; nothing of this feature runs in the application.
- **FR-012** `status` MUST NOT take the database lock or change the database.
- **FR-013** Every error about a file MUST name it; a failed `apply` MUST name the migration and the statement.

## Success criteria

- **SC-001** For every schema of the repository, `create` on an empty directory followed by `apply` gives the catalog of `EnsureCreated`.
- **SC-002** No sequence of `create` + `apply`, without a person editing, loses a row or a value.
- **SC-003** Two branches that each add a migration cannot be merged without a Git conflict or an error of the build.

## Out of scope

Down migrations; squash; checking a live database for drift (beyond what `baseline` looks at); generating a schema from a
database; indexes in the schema language; databases other than PostgreSQL and SQLite.

## Open questions for the owner

| # | Question | Recommendation |
| --- | --- | --- |
| Q1 | `== null` in the example, or `is null` as 016 decided? | `is null`. One GoodbQL, one spelling |
| Q2 | Comments: add `//` to GoodbQL, keep `#`, or both? | Both `#` and `//`; not `--` |
| Q3 | Removing a constraint is written `remove`, live, not as a commented `drop` | Yes: it deletes no data, and leaving old rules in force would break inserts the schema now allows |
| Q4 | A kept column or table keeps its foreign key, which blocks deleting the rows it refers to. Keep it, or remove it as part of `keep`? | Keep it, warn in the file, offer a commented `remove constraint` |
| Q5 | Extension: `.goqm`? | `.goqm` |
| Q6 | SQLite rebuild: `apply` rebuilds, `script` refuses | As written. Letting `script` write a rebuild would silently lose indexes and triggers made by hand |
| Q7 | A stale hash in the lock is a warning. Should it be an error in CI? | Warning; projects that want it use `TreatWarningsAsErrors` for `ORM235` |
| Q8 | Keep `--allow-destructive` now that `drop` is always written by a person? | Keep it |
| Q9 | A project changes its naming convention | Refuse (`ORM234`) in this feature. Later: a statement that renames everything |
| Q10 | Should `status` also compare the live database with the replay, to catch `sql` that changed the structure? | Not in this feature; the catalog queries of `baseline` are a start |
| Q11 | A required member on an entity that exists gets `= todo` even while every table is empty in development | Accept: delete `= todo`. A value invented by the tool is worse |
| Q12 | Data statements in a second phase, after 016 and 025 are in `main`? (Both are now.) | Yes; `sql` serves until then |
| Q13 | Does `create` need `--empty`, to start a hand-written migration? | Yes: it writes the number, the `module` line and the lock line |
| Q14 | `create` reads the schema from the compiled project (which carries the `.goql` text), as the tool in `main` does, so a project whose C# no longer compiles after a schema change has to be fixed first. Read the files of the project directly instead? | Keep the compiled project: it is what finds schemas that come in packages |

## Phases

A proposal. Each piece lands on `main` by itself with everything green. Until H the `goodb` command keeps the JSON engine,
and the new one is reached by tests alone, so no piece leaves a user with half a tool.

| Piece | What lands | Needs | Replaces in the present code | Proof |
| --- | --- | --- | --- | --- |
| A | `Goodb.Language`, also compiled into the generator: `Parsing/`, `Expressions/`, `Diagnostics/`, `Ir/`, the naming convention and the rules of `Schema/`, with `BuildCreateTable` taken out of `EntityBindingEmitter`. The C# emitters stay. `IsPackable=false` until something references it | — | Moves only; no change of behaviour | Generated output is byte-identical; `verify.sh` passes |
| B | The small fixes of the present engine: `status` only reads, a failed `apply` names the migration, an unreadable file is named | — | `MigrationRunner.PeekHistoryAsync` and `ApplyOneAsync`, `MigrationArtifactStore.LoadAll` | One test each. Optional: H replaces all of it |
| C | `Goodb.Migrations` references the library: lowering of a model to tables for any source of the model, with the folded constraints | A | `DdlTypeMap`, the constraint rendering of `MigrationDdlRendererBase`, `DeclaredConstraints`; `ColumnDefaults` moves | Same catalog from `CREATE TABLE` on both databases |
| D | Migration parser and `sql` scanner; `//` comments, in schemas too (Q2) | A | — | The scanner table; every error with its location |
| E | Replay, reading the lock, `ORM230`–`ORM238`, `ORM247`, `ORM248`, the build reading `.goqm` (with the build targets of 032 and `GoodbMigrationChecks` as a visible property). The snapshot gains the `.goql` text, left out of the JSON artifacts, and `SchemaSnapshotRegistry` adds the texts of several assemblies | C, D | — | Replaying hand-written files gives each schema of the repository; the hashes of existing artifacts do not change |
| F | `create`, writing the lock and `migration lock`, as a library | E | `SchemaDiffer` (not removed yet) | The "What `create` writes" table, one test per row |
| G | Operations to SQL on PostgreSQL, the new history, `apply`, `status`, `script`, `baseline`, `mark`, as a library | E | `MigrationRunner`, `History/`, `Baseline/`, `PostgreSqlMigrationDdl` (beside them until H) | Catalog equals `EnsureCreated`; rows survive |
| I | SQL, `apply` and `script` on SQLite, with the rebuild | G | `SqliteMigrationDdl` (beside it until H) | Every refusal of the rebuild; cascading children survive |
| J | `rebase`, as a library | F | — | Story 3 with a real Git repository |
| H | The switch: the commands use the new engine; guides rewritten | F, G, I, J | Removes `SchemaDiffer`, `MigrationArtifact`, `MigrationJson`, `MigrationChain`, both present renderers, the types of `Abstractions.Migrations` that only they use, `ColumnSnapshot.Default`; `dry-run` | Stories 1 and 2; `tooling/packaging/verify.sh` |
| K | Literals of dates, times and `Uuid` in `where` (a change of the generator alone) | — | The refusal behind `ORM065` for those types | A filter by each finds the row a parameter finds |
| L | Data statements, `ORM239` | E, G, I, K | — | A row written by a migration is found by a query, per type and database |
| M | Grammars and editor support for `.goqm` | D | — | `tooling/grammar` fixtures |

**In parallel**: A, B and K from the start. C and D after A. F and G after E. J and I do not need each other, nor does M
need anything after D. L may come before or after H.

**Packaging** (032): from piece C `Goodb.Migrations` depends on `Goodb.Language`, so that is one more package, listed in
032 and checked by `verify.sh`. The generator package carries the sources compiled in and gains no dependency. The tool
gains a reference to `Goodb.Provider.Sqlite` in H.
