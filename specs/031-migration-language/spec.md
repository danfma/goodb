# Feature Specification: The Goodb Migration Language

**Feature Branch**: `031-migration-language`

**Created**: 2026-12-25

**Status**: Approved by the owner on 2026-12-25, with one change (`keep` removes foreign keys). Built, on PostgreSQL and SQLite; the [phases](#phases) say what each piece was.

**Input**: "Replace the JSON artifacts of migrations by an intermediate language, readable and editable, from which SQL is
made for each database when it is applied."

## What changed since the first version

The design is the same. The text was checked against `main` with annotations, values that the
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

At the approval (2026-12-25):

- **`keep` removes foreign keys** (Q4). What follows from it was measured on both databases; one finding changes
  [the SQLite part](#sqlite): the library Goodb ships can drop a named foreign key without rebuilding the table.
- The open questions are [decisions](#decisions-taken-by-the-owner).
- [Phases](#phases): the small fixes of the present engine are out, data statements are the second phase, and pieces A,
  C, D and E say what their authors need.

## Summary

A migration is a text file, `migrations/0002_add_email.goml`. It says what changes in **entities and members**, in the words
of the schema, plus data statements and raw SQL. SQL is made from it for each database when it is applied.

No snapshot is stored. Replaying the files in order gives a schema, and `goodb migration create` compares that schema with
the one of the project. A new database starts from the same files.

```goodbql
# migrations/0002_add_email.goml
module app;

alter entity Customer {
  add phone: String?;
  rename mail to email;
  keep notes;          // left the schema; the column and its data stay
  drop fax;            // only ever written by a person
}

update Customer c where c.phone is null set { c.phone = "" }

postgres::sql { UPDATE app.customer SET phone = trim(phone); }   // only on PostgreSQL
sql { DELETE FROM audit WHERE id < 0; }                          // on every database
```

`where c.phone is null` is the only spelling: the predicate language (016) refuses `== null`, and data statements are
GoodbQL.

## What this depends on

Checked against `main` on 2026-12-25 (`dac9d69`, after 032). Everything this text depends on is there.

| Depends on | Spec | Needed for |
| --- | --- | --- |
| Annotations (`@table`, `@column`, `@unique`, …) | 028 | The syntax of members |
| Predicates, literals, `is null` | 016, 025 | Data statements |
| `@default`, `@generated`, `@concurrency`, `overwrite` | 029 | Members and data statements |
| Database names and `@schema` | 027 | Names, `baseline` |
| The tool reads the compiled project | 014 | `create`, `status` |
| Packages for projects outside of the repository | 032 | How `.goml` files reach the build |

A migration cannot declare what the schema cannot. A value for existing rows that the schema does not give is written in
the migration (`= value`, see [Required members](#required-members)).

## Words

- **Migration**: one `.goml` file. Its **number** is its place in the order; its **name** and the **hash** of its content are
  its identity.
- **Replayed schema**: the schema that results from reading migrations 1..n, without a database.
- **Kept**: something that left the model and stays in the database with its data, without
  [foreign keys](#keep-restore-drop).
- **Lock**: `migrations/migrations.lock`. (The advisory lock of the database is called "the database lock" here.)

## Decisions taken by the owner

They are the base of this text and are not reopened.

With the request: nothing real is deleted unless a migration says `drop`; a kept required column loses `NOT NULL`;
`create` writes `drop` and `rename` only as comments; `status` lists what was kept; `sql` and `sql(dialects)` (written `postgres::sql` and `sqlite::sql` since 038, see [`sql`](#sql)); `insert`,
`update`, `delete` with literals, compiled against the schema at that point; order by file number, no header, a gap or a
repeated number is an error; a lock file for branches and `migration rebase`; identity is name plus hash; an applied
migration that changed is refused; `migration script`; the history keeps the SQL that ran; no converter for JSON.

On 2026-12-25, approving the language (the numbers are those of the questions that were open):

| # | Decision | Where the rule is |
| --- | --- | --- |
| Q1 | `is null` only, no `== null` | [Data statements](#data-statements) |
| Q2 | Comments are `#` and `//`, not `--` | [Comments](#comments) |
| Q3 | Removing a constraint is written `remove`, live | [Entity constraints](#entity-constraints) |
| Q4 | **`keep` removes the foreign key** of a kept reference and every one of a kept entity (not what was recommended) | [Keep, restore, drop](#keep-restore-drop) |
| Q5 | The extension is `.goml` | [Files, numbers, lock](#files-numbers-lock) |
| Q6 | On SQLite `apply` rebuilds a table only when nothing else works; `script` refuses a rebuild | [SQLite](#sqlite) |
| Q7 | A stale hash in the lock is a warning | [Files, numbers, lock](#files-numbers-lock) |
| Q8 | `--allow-destructive` stays | [Keep, restore, drop](#keep-restore-drop) |
| Q9 | A changed naming convention is refused | [Files, numbers, lock](#files-numbers-lock) |
| Q10 | `status` does not compare the live database with the replay, in this feature | [Commands](#commands) |
| Q11 | A required member on an existing entity gets `= todo` even if every table is empty | [Required members](#required-members) |
| Q12 | Data statements are the second phase | [Data statements](#data-statements) |
| Q13 | `create --empty` starts a hand-written migration | [Commands](#commands) |
| Q14 | `create` reads the schema from the compiled project | [The check](#the-check-the-design-stands-on) |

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
| Collections of entities (`Set<T>`, …), abstract entities, scalars | Not compared: they have no column of their own, or are expanded. So neither are their options (`@order_by` and `@key` before [034](../034-collections/spec.md)). A collection of values ([037](../037-value-collections/spec.md)) is a column, and is compared as one |
| A module that declares no entity with a table | Not compared: at most an empty schema is there. The functions it declares are compared by the `@default` that calls them |
| Session values and policies ([041](../041-policies/spec.md)) | By name, type and setting, and by the name and condition of the policy, as the database holds them |
| Kept things | Left out of the comparison, listed by `status`. They have [no foreign key](#keep-restore-drop) |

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
convention of the lock, or it is `ORM234`. A project whose C# no longer compiles after a schema change is fixed first:
reading the compiled project is what finds schemas that come in packages (Q14).

**The replay does not see `sql`.** The rule:

- `sql` may do anything the schema cannot describe: indexes, views, triggers, functions, extensions, grants, rows, and
  tables or columns that no entity declares.
- `sql` must **not** be how the tables, columns or constraints that entities declare are changed. The tool cannot enforce
  this (it does not parse SQL). A change of that kind that needs hand-written SQL is written with [`declare`](#declare),
  which says both what the change is and how it is made.

## The language

### Comments

`#` and `//` start a comment that ends with the line, where C# ends one. `/* … */` is a comment too: it does not nest, may
take several lines, and is an error when it is not closed. Both stand in migrations **and in schemas and units**. `--` is
not a comment: it would collide with the two minus signs of `a - -b`. Inside a `sql` body the rules of the database hold
instead.

### Grammar

```text
migration   := ["without" "transaction" ";"] { statement }

statement   := "module" Name ";"                                   # scope of the names that follow
             | "create" "module" Name annotations ";"
             | "create" annotations "entity" Name "{" { member } "}"
             | "alter" "module" Name annotations ( ";" | "{" "remove" "@schema" ";" "}" )
             | "alter" annotations "entity" Name ( ";" | "{" { change } "}" )
             | "rename" ("module" | "entity") Name "to" Name ";"
             | ("keep" | "restore" | "drop") ("module" | "entity") Name ";"
             | "declare" "{" { structural } "}" "run" "{" { sql | "todo" ";" } "}"
             | insert | update | delete                            # GoodbQL, literals only
             | sql
             | "todo" ";"

member      := identifier ":" Type ["?"] annotations ["=" value] ";"   # the value is of the statement: last
change      := "add" member
             | "alter" member
             | "restore" member
             | "rename" identifier "to" identifier ";"
             | "keep" identifier ";"
             | "drop" identifier ";"
             | "add" annotation ";"                                 # @primary, @unique, @check of the entity
             | "remove" removal ";"
             | "remove" "constraint" String ";"                     # by its name in the database

removal     := "@unique" "(" identifier {"," identifier} ["," "name" ":" String] ")"
             | "@primary" "(" identifier {"," identifier} ")"
             | "@check" "(" "name" ":" String ")" | "@table"
structural  := the statements that begin with create, alter, rename, keep, restore or drop
Name        := [ module "." ] identifier
value       := literal | "std::now()" | "todo"
sql         := [ database "::" ] "sql" "{" text "}"
database    := "postgres" | "sqlite"
```

A statement that ends in `}` takes an optional `;`. Any other ends in `;`.

`annotations`, `member` and `Type` are those of the schema and are read by **the same parser** (`removal` is the
migration's own: the schema has no removal). Collections of entities (`Set<T>`, …), with their options ([034](../034-collections/spec.md)), are not written
in migrations: they have no column, and the replay does not check the rules about them. A collection of values
([037](../037-value-collections/spec.md)) is a column, and is written as a member is: `tags: Set<String>;`. All words (`create`, `keep`,
`to`, …) are contextual: a member may be called `keep`.

### Entities, not tables

The language says entities and members, with the annotations of the schema.

*Why*: the parser is shared; data statements compile against what the file has declared; one file serves both databases
(tables, types and names differ between them, the model does not); and `create` can compare like with like. The price is that
a table name is not visible in every statement. `migration script` shows the SQL.

```goodbql
create module app;

create entity Customer {
  id: Int @primary;
  email: String @column("e_mail") @unique;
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

A `module x;` line sets the module of the names that follow, as in a schema file; `create module x;` sets it too. It creates
nothing: a module has to be created before anything is created in it (`ORM236`). The line may be
left out while the replayed schema has one module; `create` always writes it, so that a second module arriving through a rebase makes nothing
ambiguous. A name may also be written `app.Customer`.

```goodbql
create module sales @schema("public");     # the database schema of the module
alter module sales @schema("shop");        # moves its tables: ALTER TABLE … SET SCHEMA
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
scalar Money extending Decimal @min(0);     create entity Invoice {
abstract entity Audited {                     id: Long @primary;
  created_at: DateTime;                       created_at: DateTime;
}                                             total: Decimal @min(0);
entity Invoice extending Audited {          }
  id: Long @primary;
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
  alter phone: String? @max_length(80);        # restates the whole member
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
| Any other type, of a member or of the key that a reference takes its type from | Error `ORM236`, at the statement: write it with `declare`. `restore` of a kept column holds to the same |
| Required → optional | `DROP NOT NULL` |
| Optional → required | Fill the `NULL`s with `= value` if written, then `SET NOT NULL` |
| Constraints | Dropped and added; one that differs only in its name is [renamed](#constraint-names) |
| `@default`, `@concurrency` | [The default of the column](#values-that-the-schema-fills) is set or dropped |
| `@generated` gained or lost | Error `ORM243`: write it with `declare` |
| `@primary` | Error `ORM243`, unless only its name changes: write it with `declare`. The files cannot say whether rows or references depend on the key |

A widening of the type of a **key** also alters every column that refers to it (a [kept column](#keep-restore-drop) does
not) (the tool drops those foreign keys, alters all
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
it destroys nothing. So `drop` stays the one word that deletes, and `create` writes `remove` as a plain statement: leaving
old rules in force would refuse inserts that the schema now allows.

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
alter author: User @column("author_ref");   # renames the column and the foreign key
keep reviewer;                              # column stays; foreign key and NOT NULL go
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
- The schema `public` is never dropped or renamed: `drop module` or `rename module` of a module in it runs nothing on the
  schema.
- A `rename` runs what the names in the database need, which is **nothing** when `@column` or `@table` keeps them. The
  migration still records it, because later data statements use the new name.
- A `rename` and the `alter` that restates what it renamed, written right after it (in the same block for a member, as
  the next statement for an entity), are **one change**: the database goes from the names before both to the names after
  both. So adding `@column` together with the rename runs nothing:

```goodbql
alter entity Customer {
  rename mail to email;
  alter email: String @column("mail") @unique;   # the column keeps its name: no SQL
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

**A reference means an entity, not a name.** The name in a member's type is read by the statement that declares the member,
or, when the module has no entity of that name yet, when one first shows up there. From then on the reference stays with
that entity through every rename and move, its own and the target's, and at the end of the file the two have to be in one
module (`ORM236`). An `alter` that restates a reference reads the name again when the module has an entity of it. Without
one, the member stays with its target if that is the name the target has now; the name it had before a `rename` is refused.

### Keep, restore, drop

`create` writes `keep` for a member, entity or module that left the schema.

**A kept thing has no foreign key** (Q4). A key that stayed would refuse deletes of rows that the application can no longer
see it refers to. Removing it deletes no data.

`keep` of a member:

- the column and its data stay, and so does a `@unique` over it alone;
- the foreign key of a reference is removed, **if it is there**: it is looked up by name, or by its column and the table
  referred to (one made by hand to another table stays);
- a required column loses `NOT NULL`, or every new insert would fail;
- **every `@check` that names it, and every `@unique` over it and other members, is removed**, as part of `keep`. So is a
  `@unique` over one part of a composite reference, or over a column that the reference shares (040). They are
  rules the schema can no longer state, and they can refuse new rows: `@check(phone is not null || email is not null)` would
  refuse every insert without an email once `phone` is no longer written. No data goes with them;
- the default of the column stays, so a kept member with `@default` or `@concurrency` is filled for new rows;
- **when the tool cannot**: a column of the primary key cannot be nullable (PostgreSQL: `42P16`). That is a change of key,
  which `create` writes as `declare … todo`, not as `keep`. A hand-written `keep` of a key member is error `ORM236`.

`keep entity` leaves the table, its columns, its rows and its other constraints, and **removes the foreign key of every
reference it still has**, one to itself included, one in its primary key included (the key
itself stays). `keep module` leaves the database schema; its entities are each kept first, so no key leaves or enters a
kept table: a live entity cannot refer to a kept one.

**The replayed schema knows that the key is gone.** A kept reference is a column of the type the key of its target had, the
target it referred to, and no foreign key. Nothing later looks for that key, removes it again or counts its name, and
`create` does not take it for one that is there. Nothing about it is stored elsewhere: it follows from the files.

- A widening of the type of the target's key does **not** alter a kept column: it no longer refers to it. `restore` does.
- A rename or a move of the target is followed. Once the target is dropped, the kept column remembers only that it is
  gone: a new entity of the same name is not taken for it.
- A kept entity takes `alter entity E { drop x; }` and `remove constraint "…"`, and no other change.
- What is kept is held to the rules of a schema when it is kept, since nothing reads it again (what is wrong is said
  where it would be for a live entity, at the last statement that touched it): a kept
  entity as a whole (a constraint that names a member it does not have, a column name that PostgreSQL reserves, a member
  whose type is none), a kept member as it is declared.
- A kept table, column or name is taken: no other table, live or kept, is that table at any point (`ORM236`), two members
  of an entity are not on a column that one of them keeps (`ORM236`), and no other constraint has a kept name (`ORM032`).
  Every `unique` over a kept member alone stays, however many it has.

`restore` brings a kept thing back, with its data. A required member comes back with `= value` for the rows written
meanwhile, which may hold `NULL` (or the default, when the column has one):

```goodbql
restore notes: String?;       # in an entity
restore entity Coupon;
```

**`restore` of a reference puts the foreign key back**, and `restore entity` those of its members. The key is added where
those of `create` and `add` are ([Order](#order)). While the key was gone, rows may have been written, and rows they refer
to deleted, so:

- `create` writes a warning with the query that finds them ([Warnings](#warnings-and-errors-over-existing-rows));
- `apply` fails with `ORM244` and that query, and the migration is rolled back whole. The rows are repaired by a data
  statement or `sql` written **above** the `restore` line, which runs before the key is added;
- what no query can find: a deleted key value given to a new row, to which old rows now point. Generated keys are not
  given twice; keys that the application chooses may be;
- the column takes the type of the target's key of that moment, by the rules of `alter` (a widening runs, any other type is
  written with `declare`);
- a `restore` whose target is not in the schema at the end of the file is `ORM236`. If the target was **dropped**, a member
  is restored with a value type, or dropped: the values in its column are keys of rows that are gone, and are not attached
  to those of another entity. For `restore entity E`, write `alter entity E { drop x; }` above it;
- a kept reference is restored to **its own target**, under the name that the target has now: after
  `keep customer; rename entity Customer to Client;`, `restore customer: Client?;` is taken, and `restore customer: Customer?;`
  is `ORM236`, saying that the reference is of `Client`, whether or not a new `Customer` was created. In a
  [`declare`](#declare) both are taken, as a change of key is: its `run` is what gives the column the keys of another entity.

`add` of a member that has the name or column of a kept one is error `ORM236`, which says to write `restore`, or `drop` and
then `add`. Silently adopting old data is the wrong default, and so is silently deleting it.

`drop` deletes: a live or a kept thing. A `drop` of a kept reference removes only the column, the key being gone.

```goodbql
alter entity Customer { drop fax; }
drop entity Coupon;
drop module legacy;     # DROP SCHEMA, without CASCADE, after every entity of it was dropped
```

`apply` and `script` still ask for `--allow-destructive` for a migration that holds a `drop` (Q8): the author of the file
and the person who applies it to production are not always the same.

`status` lists what is kept:

```text
Kept (in the database, not in the schema):
  app.Customer.notes   column "notes"   since 0003_tidy_customer
  app.Coupon           table  "app"."coupon"   since 0004_no_coupons
```

#### What can still stop a `drop entity`

A kept column does not: it has no key left. What can:

| What refers to the table | When | Result |
| --- | --- | --- |
| A live member of **another** entity | At the `drop` statement | `ORM236`: `keep` or `drop` that member first. Two entities that refer to each other: drop one reference first, or keep both entities and then drop them |
| PostgreSQL: a view, a foreign key made by hand, a column of the table's row type | `apply` | `2BP01`, reported as `ORM251`. Nothing is taken with the table: there is no `CASCADE` |
| SQLite: a foreign key made by hand with rows that refer | `apply` | `FOREIGN KEY constraint failed`, `ORM251` |
| SQLite: a view or trigger, or a foreign key made by hand without such rows | **SQLite drops the table anyway** and leaves them broken; a broken view then fails every later rename and `DROP COLUMN` | `apply` MUST refuse (`ORM249`) and roll back: it reads the foreign keys of the other tables, and after the drop has SQLite check the schema (a rename of a scratch table reports a broken view or trigger) |

`DROP SCHEMA` without `CASCADE` fails while anything is in it (verified, `2BP01`), so an object that someone made by hand
is never taken with it.

### Required members

A required member added to a table with rows has no value for them (PostgreSQL: `23502`). The files cannot say whether a
table has rows, so `create` asks for a value even while every table is empty, in development for one (Q11): delete
`= todo` there. A value invented by the tool is worse.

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
does not fill the `NULL`s of a column that exists, so optional → required still writes `= todo`. With `@unique`, optional →
required and a required member restored take the three steps too.

For a value that depends on the row, add the member as optional, fill it with `update` or `sql`, then `alter` it to required.

### Values that the schema fills

A migration says them as the schema does (029), and that is their **neutral form**: the annotation, with the literal as
written and the type of the member, or `std::now()`. No SQL is in the file or in the replayed schema.

```goodbql
create module app;

create entity Order {
  id: Long @primary @generated;
  created_at: DateTime @default(std::now());
  status: String @default("open");
  version: Int @concurrency;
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
`ColumnSnapshot.Default`, which held the text PostgreSQL reads (`now()`, `DATE '…'`), went with the JSON engine (H).
So existing snapshots are read like this:

- those inside JSON artifacts are not read: there is no converter;
- an assembly built before this feature carries no `.goql` text, and the tool refuses it by name and says to build it with
  the version of the tool (possible with `--no-build`, or a package built earlier).

### `sql`

`sql { … }` runs on every database; `postgres::sql { … }` and `sqlite::sql { … }` in that one only. `database::thing` is
the rule of the whole language: it exists in that database only, as `std::now()` belongs to `std`. There is no form that
names a list: write one block for each. Neither word is reserved, and only `sql` directly after `postgres::` or
`sqlite::` is read as the block of a database. Any other name before `::` is `ORM380`.

`sql(postgres) { … }`, which named the databases before, is `ORM105` with the new text (`sql(postgres, sqlite)` is `sql`),
and `tooling/convert-annotations` rewrites it. The hash of a migration is that of its text, so a rewritten file is locked
again (`migration lock`).

The other database skips a block, and `apply` says so:

```text
0005_search.goml(3): this 'sql' block is for SQLite alone: nothing of it runs on PostgreSQL.
```

The body is sent as it is, inside the transaction of the migration. It may hold several statements. It may not hold
a statement that begins, ends or marks a transaction (`ORM238`): `BEGIN`, `START`, `COMMIT`, `END`, `ROLLBACK`, `ABORT`,
`SAVEPOINT`, `RELEASE` and `PREPARE TRANSACTION`. The `BEGIN … END` of a SQLite trigger and the `BEGIN ATOMIC … END` of a
PostgreSQL function are bodies, not statements. Nothing is substituted in it.

On PostgreSQL the statements are sent **one at a time**, each as written, cut at the `;` that the scanner reads as the
end of one (measured: the driver splits and rewrites a command itself, and misreads a `BEGIN ATOMIC` function; with a
positional parameter it sends the text untouched, and PostgreSQL then takes one statement). A failure names the block.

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
postgres::sql {
  DO $$ BEGIN RAISE NOTICE '}'; END $$;   -- braces and quotes inside a dollar quote do not count
}
```

A `$1` that asks the sender for a value (outside texts, comments, routines and `PREPARE`) is sent with no value, so that
the server refuses it (`42P02`, or `08P01` where it inferred a type for it), and `ORM251` says why: the parameter that keeps the driver from rewriting a statement never stands for it.

PostgreSQL bodies are read with `standard_conforming_strings` on; `apply` and `script` set it. An unterminated string,
comment or dollar quote is `ORM238` at the line where it starts.

### `declare`

For a change the tool cannot write, and for one already made by hand:

```goodbql
declare {
  alter entity Customer { alter id: Uuid @primary; }
} run {
  postgres::sql { … statements written by hand … }
  sqlite::sql   { … }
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

postgres::sql { DROP INDEX CONCURRENTLY IF EXISTS app.customer_email_idx; }
postgres::sql { CREATE INDEX CONCURRENTLY customer_email_idx ON app.customer (email); }
```

- It holds `sql` blocks only, **exactly one statement in each** (`ORM247`): PostgreSQL runs several statements sent
  together as one implicit transaction, and an empty block runs nothing. `todo;` and `module x;` are `ORM247` there too.
- The database lock is the one of the whole run ([History of a database](#history-of-a-database)): a session's, since the
  lock used elsewhere lasts as long as a transaction, and two processes would otherwise run the file at once.
- Its history row is written after the last one. If a statement fails, the earlier ones stay, and the next `apply` runs the
  file from the top, so each statement has to bear running twice. A failed `CONCURRENTLY` build leaves an invalid index,
  which `IF NOT EXISTS` would accept: hence the drop before the create.
- Structural statements stay transactional, so a failure never leaves half of a model change behind.

`ALTER TYPE … ADD VALUE` runs in a transaction, but the new value cannot be used before it commits (`55P04`): use it in the
next migration.

### Data statements

`insert`, `update` and `delete` are those of a mutation, with literals and `std::now()`, without parameters, `with` or
`returning`. They follow GoodbQL in everything, so absence is `is null`, never `== null`.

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
- A data statement has no parameter, so it depends on what a `where` writes itself: the literals of `Date`, `Time`,
  `DateTime`, `LocalDateTime` and `Uuid` (piece K, done) and `std::now()`, as in "delete the sessions that ended before
  a date".
- The literals are written into the SQL, in the form each database stores (an upper-case `Uuid` on SQLite, the fixed
  `DateTime` text). A test must show that a row written by a migration is found by a query that binds the same value.

This is the **second phase** (Q12), piece L.

**One translation.** A data statement is read by the parser of mutations, judged by the rules of mutations and planned by
the planner of mutations, against the replayed schema at its line; its SQL is written by the renderers of the generated
code. The one difference is that a value which a mutation binds as a parameter is written into the statement. There is no
second translation of statements to SQL.

What follows from it, and what this text did not say (each the narrower reading):

- **Refused**: parameters, `with`, `returning`, and so `when`; a statement of the form that inserts many rows. `on conflict`
  is part of an `insert` of a mutation, and is taken.
- **Names** are resolved as in a mutation of the module in force: the entity of that module, else the only one of the name.
  Without a `module x;` and with several modules, a name that two have is ambiguous.
- **Functions**: `std::` functions as in a mutation. A call of a function of the database that a person writes is
  refused. A `@default` that calls one and is **left out** of an `insert` is called, as the `insert` of a mutation does:
  the function as declared at that line of the history, of its own module or of another (072). Where the function has no
  name for the database of the migration (`postgres::` alone, on SQLite), `apply` runs no pending migration and
  `script` writes nothing, and both say to assign the member. A function that is not in the database is
  refused by the database (`ORM251`).
- **Session values**: a migration has no session, so a `session::x` written in a statement is `ORM239`, as is an
  `insert` that leaves out a member whose default is `session::x`, which says to assign it.
- **Positions of a `List`**: the replayed schema has no collections of entities, so an `insert` computes no position, and the
  member is written.
- **Collections of values** ([037](../037-value-collections/spec.md)): what a mutation does with literals, `+=`, `-=` and
  `[key] =`. A whole collection is assigned from a parameter alone, so it is refused.
- A text with the character `U+0000`, or with half of a surrogate pair, cannot stand in a statement: `ORM239`.
- **Complete model** (`ORM236`): the entity written, and every entity that it reaches by references, has its references and
  passes the rules of a schema at that line.
- **Errors**: what the parser of a mutation cannot read is `ORM230`; every other error that a mutation would have is
  `ORM239`, at its place, with the words of that error. A warning keeps its own code. Where the statement names a member or
  an entity that an earlier line dropped or renamed, the message says which line.
- **Running**: in the transaction of their migration, in the order written. A migration `without transaction` holds none
  (`ORM247`). `apply` says, after the migration is committed, how many rows each statement changed: those of the statement
  itself, not of cascades or triggers. A statement that the database refuses is `ORM251`, and nothing of the migration
  stays. `script` writes the statements with the rest, and is what `dry-run` was.
- **SQLite checks foreign keys at the commit** ([SQLite](#sqlite)), PostgreSQL at the statement: a row that a later
  statement of the file gives its parent is taken by SQLite and refused by PostgreSQL. For the same reason a delete does
  not run the `ON DELETE` of a key made by hand on SQLite, and the check before the commit refuses what is left.
- **Generated keys**: `overwrite` writes the key and, on PostgreSQL, leaves the numbering where it was, as in a mutation.


### Order

Statements run **as written**. What the tool generates for one statement it orders itself (constraints removed before their
column, keys renamed aside when two exchange names).

Besides what is said about [renames](#rename) and [constraint names](#constraint-names), the one exception is
**foreign keys**: those that `create`, `add` and `restore` bring are added after the structural statements around them,
before the next `sql` or data statement or at the end of the file, as the present renderer does. So two entities that refer to each
other can be created in any order:

```goodbql
create entity Team { id: Int @primary; lead: User?; }
create entity User { id: Int @primary; team: Team; }
# CREATE TABLE team; CREATE TABLE user; ADD team_lead_id_fkey; ADD user_team_id_fkey
```

The model must be complete for every entity a data statement touches, and at the end of the file (`ORM236`). One rule is
checked at its statement: [`drop entity`](#what-can-still-stop-a-drop-entity) while another entity refers to it.

## What `create` writes

| Change in the schema | Written | Form |
| --- | --- | --- |
| New module, entity, optional member or reference | As it is | `create …`, `add x: T?;` |
| Required → optional; wider type; looser constraint | As it is | `alter x: T?;` |
| Constraint removed | As it is | `alter` of the member, or `remove @…;` |
| Member, entity or module gone | As it is, **as `keep`**; for a reference, or an entity with references, a comment says that the foreign keys go. Members before entities, and an entity before the one it refers to | `keep x;` plus `// drop x;` |
| Kept member back, optional, same type | As it is, commented warning | `restore x: T?;` |
| Kept member back, required, no `@unique` | With `= todo` | `restore x: T = todo;` |
| Kept member back, required and `@unique` | With `todo` | `restore` optional, fill, require |
| Kept entity or module back | As it is, commented warning | `restore entity E;`, then `alter` for what differs |
| Kept reference back, alone or with its entity | With the warning and [the query](#warnings-and-errors-over-existing-rows) | `restore x: T?;`, `restore entity E;` |
| Kept member back with a type that does not widen | **Cannot write** | `declare` skeleton |
| `@column`, `@table`, `@schema` changed (same member or entity name) | As it is | `alter …` (renames in the database) |
| `@unique`, `@check`, a narrower bound | With a warning comment | it may fail on existing rows |
| One name gone and one added of the same type | `add` and `keep`, with a commented suggestion | `// rename mail to email;` |
| The same, when both use **one column** (`@column`) | `todo` and a commented `rename` | `add` and `keep` of one column cannot run |
| Required member without `@default` or `@unique` added to an entity that exists; optional → required, no `@unique` | With `= todo` | the value for existing rows |
| Required member with `@default`, or `@concurrency`, and no `@unique` or `@primary`, added to an entity that exists | As it is | `add` |
| `@default` or `@concurrency` added, changed, removed | As it is | `alter` of the member |
| `@generated` added or removed on a member that exists | **Cannot write**: `declare` skeleton | |
| Only the `name:` of a constraint changed | As it is | `alter` of the member, or `remove` and `add` in one block |
| One entity gone and one added over the same table | `todo` and a commented `rename`, with the module of the new name when it is another, and the `@table` that it needs to keep its table; a kept one is restored first, with its module | `rename entity a.A to b.B;` |
| A member over the column of another that left | `todo` | `rename`, or another column |
| New `@unique` required member on an entity that exists; optional → required with `@unique` | With `todo` | add or keep it optional, fill, require |
| Type that does not widen; key added, removed or changed | **Cannot write**: `declare` skeleton with `todo` | every statement that depends on it is **inside** the same `declare` |
| Text of `sql`, data statements, indexes | Never | a person writes them |

The skeleton, for a key that changed type:

```goodbql
# create cannot write this change. Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks, or leave `run {}`
# if every database already has it (see `migration mark`).
declare {
  alter entity Customer { alter id: Uuid @primary; }
  alter entity Order    { alter customer: Customer; }      # depends on the key
} run {
  todo;
}
```

Nothing in the block runs by itself. When it also creates an entity, because a reference in it points there, a comment
names the tables that the SQL has to make.

A new entity whose table is that of a kept one is `ORM236`.

## Warnings and errors over existing rows

A constraint or a required column over rows that do not satisfy it fails in the database (`23502`, `23503`, `23505`,
`23514`). `create` cannot know what rows there are, so it marks each such statement with a comment. `apply` turns the failure
into `ORM244`, with the query that lists the rows, as it does for foreign keys today. The migration is rolled back whole.

For a reference that comes back, the comment carries the query, for each database, since their table names differ:

```goodbql
alter entity Order {
  // The foreign key of "coupon_id" comes back: rows may refer to a Coupon that is gone. Find them with
  // PostgreSQL: SELECT child.* FROM "app"."order" AS child LEFT JOIN "app"."coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
  // SQLite:     SELECT child.* FROM "app.order" AS child LEFT JOIN "app.coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
  restore coupon: Coupon?;
}
```

## Files, numbers, lock

`migrations/NNNN_name.goml` (Q5): at least four digits, then a name of `a-z`, `0-9`, `_`. No header. The numbers are 1, 2, 3…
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
  it at replay. A project that changes convention gets `ORM234`: it is refused (Q9). A statement that renames everything
  may come later.
- The lines must name the files, in the same order (`ORM234`).
- A **hash** that is stale is a warning (`ORM235`), not an error (Q7; a project that wants an error in CI adds `ORM235`
  to `WarningsAsErrors`): a migration that was not applied may be edited freely, and
  `create` itself writes lines that people then edit. `goodb migration lock` rewrites the hashes, and adds the
  lines of files that come after all of its own. What protects an **applied**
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
ORM236 migrations/0002_add_mobile.goml(4): Customer.phone already exists; 0002_add_phone added it at line 5.
Nothing was changed. Edit one of the two files and run rebase again.
```

It refuses, and changes nothing, when the files or the locks cannot be read whole (a name that is not one of a migration,
two files with one name, another naming convention, a newer language), and when it does not know an order:

- the other lock lists a migration that no file here has: merge that branch first;
- two of mine have **one number** (`ORM231`);
- the lock lists two of mine **in another order than their numbers** (`ORM234`). So it is after the second commit of a
  `git rebase` when each of two commits brought a migration: the first one was renumbered above the second. Rename the
  files, and put the lines of the lock in that order;
- a line of the lock cannot be read (`ORM234`, at that line), since writing the lock again would lose it, and the order
  it gives.

A migration of mine that has no line in the lock is taken in the order of its number, which is all there is to know it by.
Taking a line out by hand while a conflict is resolved therefore takes out what the lock said about its order: the result
names the files that were renumbered.

A name is all that says whose a migration is. The lock never gets a new hash for a file that the other lock lists: it stays the
one of that lock, or the one that `migration lock` wrote here for the file as it is, and one that differs is `ORM235`. A
line of mine whose file is gone leaves the lock, and the result names it. Stopped half way, `rebase` is run again and
finishes.

`--onto` defaults to the default branch of `origin`, as it was fetched last. Without Git: `rebase --move add_mobile`. After a rebase `create` shows
whatever the merged schema still differs in.

Two migrations with the **same name** from two branches are either one path (Git reports an add/add conflict) or two numbers
(`ORM233`). Rename the one that is not yet in `main`.

## History of a database

`"goodb"."migration_history"`:

| Column | |
| --- | --- |
| `name` | Primary key |
| `hash` | Of the file |
| `position` | The order in which this database got it |
| `applied_at`, `tool_version` | |
| `how` | `apply`, `script`, `baseline` or `marked` |
| `sql` | The SQL that ran, as sent (empty for `baseline` and `marked`) |

**A schema of its own.** The history is in the schema `goodb`, and every statement names it with that schema, those of a
script too: no search path, role or module decides where it is. (Under the default path `"$user", public`, a role named
as a module changes its current schema with the first migration that creates it, and a history looked for there would be
missed, and every migration run again.) The name of the schema is a parameter of the library, `goodb` when not given, for
two applications in one database; the tool gets an option for it. A name of more than 63 bytes or that starts with `pg_`
is refused. The schema and the table are created only where they are not there, since PostgreSQL asks for the right to
create before it looks: a role that may only read and write the history can apply.

No module and no entity may have its tables in the schema of the history (`ORM236`). A build refuses `goodb`, the default;
with another name, `apply` and `script` refuse, before anything runs, the migrations whose statements name it. A `sql`
block is not read.

**A history of an earlier version** was `goodb_migration_history`, in whatever schema the search path gave. Such a table
with rows, in **any** schema of the database, is `ORM246`, for `apply` and in a script; so is one that the role may not
read. An empty one is left alone. SQLite, which has no schemas, keeps the name `goodb_migration_history`.

**The lock of `apply`.** One run holds one advisory lock of a **session** from before it reads the history until it ends;
the key is the one the providers lock a schema change with. It is asked for again and again (`pg_try_advisory_lock`), not
waited for: a statement that waits holds a snapshot, which `CREATE INDEX CONCURRENTLY` in the run that holds the lock
waits for (measured: a second `apply` that polls lets it end). A second `apply` waits for the first and then finds nothing
to do.

**The session that holds the lock runs the migrations**, so that losing the lock with it (`idle_session_timeout`, a proxy,
an administrator) is losing the run, and `apply` needs one connection only. Before each migration the session is made as
one that has run nothing: `SET SESSION AUTHORIZATION DEFAULT`, `RESET ROLE`, `RESET ALL`, `CLOSE ALL`, `UNLISTEN *`,
`DISCARD PLANS`, `DISCARD TEMPORARY`, `DISCARD SEQUENCES` and `DEALLOCATE` of what `PREPARE` made: `DISCARD ALL` would
give the lock up. A `sql` block may give it up itself (`pg_advisory_unlock_all`), so before each migration `apply` looks
that it is still held, and stops with `ORM251` when it is not; without a transaction it looks after each statement too,
and leaves the file there, unrecorded. An advisory lock of its own that a `sql` block takes is
held until the run ends.

In the transaction of a migration its **record goes first**, so that whoever records the same name meanwhile, a script
for one, fails before changing anything. Its `position` is one more than the largest there is.

The number is never stored: a developer who applied `0002_add_email` and then rebased does not run it again as `0003`.

- Applied name with another hash: refused (`ORM240`).
- Applied name that no file has: refused (`ORM241`). If a file has the same hash under another name, the message says it was
  renamed and what to run (`mark old --forget`, then `mark new --applied`, in this order). `mark --applied` refuses a
  history that would not replay (`ORM250`), so a migration recorded later that needs it is forgotten first and marked again
  last.
- **Order.** After a rebase, this database may have `add_email` already and get `add_phone` (now before it) later. The
  replay checked file order, not this one. So `apply` first replays in **this database's order** (history by position, then
  pending) and refuses with `ORM242` if that fails or ends in another schema than file order. Data statements and `sql` that run in
  another order than the files are reported as a warning, since the replay does not see what they do. The message tells how to record the history again,
  and to move a migration after the others (#140).
"Another schema" is told by the live schema and by what is kept. The pending migrations run with the SQL of the replay in
this database's order, since a statement's SQL depends on what stands before it.

## Commands

| Command | Does | Needs |
| --- | --- | --- |
| `migration create [--name n] [--empty]` | Writes the next file and the lock line; with `--empty`, only the number, the `module` line and the lock line, to be written by hand | Project |
| `migration apply [--allow-destructive]` | Runs what is pending | Database |
| `migration status [--check] [--strict]` | `UpToDate`, or each of `Pending`, `Drift`, `Diverged` that holds; lists kept | Database for pending and diverged; project for drift |
| `migration script --provider p [--from n] [--to n] [--allow-destructive]` | SQL for one database | Files only |
| `migration rebase [--onto ref] [--move name]` | Renumbers after another branch; with `--move`, puts one migration after all the others, without Git | Files, Git |
| `migration lock` | Rewrites the hashes of the lock, and adds the lines of files that come after all of its own | Files |
| `migration baseline [--through n]` | Records as applied, for a database that has its tables | Database |
| `migration mark n --applied \| --forget` | Records, or forgets, one migration without running it | Database |
| `migration mark --converted [--accept a,b]` | Writes the new hash of the applied files that were converted to a newer syntax | Database |

`dry-run` is replaced by `script`.

`mark --converted` (#134) writes the hash of every applied migration whose file has another one, in one transaction
under the lock of `apply`, and nothing else of the record but for what `--accept` names. It does so only where the SQL of the history is the SQL of the
file for that database, a CRLF read as a LF. Where SQLite decides what runs (a rebuild), the files are run on an empty
database in memory that attaches no file, and the number that a rebuilt table had given is left out of the comparison. It
refuses, with nothing written: a history that is not there or has no migration; a record without its file (`ORM241`);
SQL that differs, or a record without SQL, unless `--accept` names it; a removal by name that the SQL of the record does not
show; and what it cannot run to compare (`ORM250`). What makes no SQL on that database is not compared. Of an accepted
migration with other SQL the record holds the SQL of the file from then on (#408), and a name that needs no acceptance is
refused.

`status` compares the database's history with the files, not the live tables with the replay, so `sql` that changed the
structure goes unseen (Q10).

A table or a column of the applied migrations that is not in the database is `Diverged` (`ORM665`, #151): one line for
each table, with the migration that made it, and nothing else of it. `mark` records without looking for them.

`status` only reads. It never takes the database lock and creates no table: a database without a history table has
nothing applied. So it answers while an `apply` runs, reporting what is committed. (The JSON engine
created the table when it was not there, and waited for the lock.)

A migration that fails is named: file, line, the SQL, the message of the database, and what was applied before it
(`ORM244` for rows that refuse, `ORM251` otherwise). A migration with no SQL for PostgreSQL (`ORM243`) stops `apply` in
its turn, as one that drops without `--allow-destructive` does, and `script` writes nothing with it; one that has a
call with no name for the database stops `apply` before the first pending migration. A `sql` block for
SQLite alone is warned about. Without a transaction, also which statements of that file ran; a
cancellation says the same.
"Rows that refuse" are the failures of the statements the tool writes for a required column, a `unique`, a `check` or a
foreign key, which come with the query that finds them; a failure of the same SQLSTATE in a `sql` block is `ORM251`. A
failure at the commit (a deferred constraint of a `sql` block) names the migration and no statement.

**When the answer of a commit is lost** (or that of the record without a transaction), the migration may have been
applied. `apply` looks for its record with a new connection. There: it is applied, and the run ends (with `ORM251` when
others are pending, to be run again). Not there: `ORM251` says that **it is not known**, since the server may still be
writing it. A commit that has begun is not cancelled. Without a transaction, the message also lists the statements that
ran, and one whose answer was lost is said to have perhaps taken effect.

A statement of a migration takes as long as it needs: it has not the time limit of the client (30 seconds by default in
Npgsql), which a large index or table outlasts. A `Command Timeout` that the connection names is kept. What the tool runs for
itself (the history, the session) keeps the limit, so that a server that is gone does not hold it.

Over a history that cannot be read (`ORM246`) `status` says `Diverged`, and nothing of what is pending.
`mark --applied` refuses a migration that is recorded, one that would give the history an order that does not replay (what
it needs is marked first), and `mark --forget` one that is not recorded, all with `ORM250`;
`--forget` takes the name of a migration that no file has.
It also refuses when the history left would not replay, except for the last record and one without its file (#140).

`status` without a connection reports drift and the state of the files, which is what CI needs. Drift is what `create` would
write, asked under its conditions (below, "Refused"): where `create` refuses, a `todo` left in a file included, drift is
not looked at, and `status` says why. It ends with 1 when
`Diverged`, and with `--check` also when `Pending` or `Drift`, or when drift could not be looked at. With `--strict` it
also ends with 1 when it gives any warning or error, a `todo` left in a file included, and one line more on standard error
says so; without the option nothing changes. A folder that is not there yet counts as neither. A CI job therefore runs `goodb migration status --check --strict`.

### `script`

For those who apply with another tool. `status` then works. The script takes the lock of the database for its run, so that
it does not run beside an `apply` or another script; it creates the schema and the table of the history where they are not
there, and has one block per migration:

```sql
-- 0002_add_email  sha256:b41c…
SET SESSION AUTHORIZATION DEFAULT;  -- and the rest of what makes a clean session
BEGIN;
DO $goodb$ … refuse a history of an earlier version with rows … $goodb$;
DO $goodb$ … refuse when the lock of the database is not held … $goodb$;
DO $goodb$ BEGIN IF NOT EXISTS (SELECT 1 FROM "goodb"."migration_history" WHERE "name" = 'create_shop')
  THEN RAISE EXCEPTION 'create_shop has to be applied first'; END IF; END $goodb$;
INSERT INTO "goodb"."migration_history" (…) VALUES ('add_email', 'sha256:b41c…', …, 'script', '…');
ALTER TABLE "app"."customer" ADD COLUMN "email" text;
COMMIT;
```

The guard and the insert come **first**. Without the migration before it, or run a second time, the block fails at once, the
transaction is aborted and nothing else in it takes effect, even in a tool that goes on after an error. Each block begins
as a session of its own, as `apply` gives it, with `standard_conforming_strings` on: a role, a time zone or a temporary
table of one migration is not there for the next. So a role that the script has to run as is one of the connection
(`PGOPTIONS="-c role=…"`), not a `SET ROLE` before it. It waits for the lock with `statement_timeout` off. The script waits for the lock in a `DO` that commits between two
asks, which a tool that sends the whole file in one transaction refuses when another holds the lock.

A block without a transaction also guards **its own name**, which a record that comes last cannot: run a second time with
`ON_ERROR_STOP=1`, it stops before its statements.

**Without a transaction nothing can stop the statements that follow an error.** Such a block has its guards, which report,
but a tool that goes on runs the statements below it, and its insert. The script says so above the block: run it with
`psql -v ON_ERROR_STOP=1`.

A script is for `psql` or a tool that reads SQL as it does: in a `sql` body a `\` outside of quotes, or a `:name` that the
tool knows as a variable, is read by the tool and not by the server.

SQLite does not abort a transaction that way, so its script says in a header that it must be run with `sqlite3 -bail`. It also
says when it needs the collation `goodb_decimal`, which the Goodb provider registers and the plain `sqlite3` shell does not
have: a `Decimal` column fails there, and `-bail` stops. A migration `without transaction` is written without `BEGIN`, with
its insert last. A script cannot look into a database, so it cannot write a SQLite table rebuild
([below](#when-script-cannot)).

## SQLite

`apply` supports SQLite in this feature. **It rebuilds a table only when nothing else works** (Q6): wherever an
`ALTER TABLE` gives the table that the change asks for, that statement runs, and `script` writes it.

Measured with the library the provider's packages bring (it reports 3.54.0), with rows in the tables, inside a
transaction:

| Change | In place | How |
| --- | --- | --- |
| Add a column, a reference included; rename; `SET`/`DROP NOT NULL`; add or drop a `check` | yes | documented `ALTER TABLE` |
| **Remove a named foreign key** | yes | `ALTER TABLE t DROP CONSTRAINT name`. Also inside a transaction with foreign keys on, and it rolls back. **SQLite documents this statement for `NOT NULL` and `check` only** |
| Drop the column of a reference | yes | that statement, then `DROP COLUMN` (alone, `DROP COLUMN` is refused while the key names the column) |
| Remove a foreign key that has no name | **no** (`no such constraint`) | rebuild |
| Add a foreign key to a column that exists | **no** (syntax error) | rebuild |
| Add a foreign key of several columns (040) | **no**: `ADD COLUMN` takes the key of its column alone | rebuild |
| Add or remove a primary key or `unique`; change a type; change or drop a default; drop a column that a `unique` or the key names | **no** (`constraint may not be dropped`) | rebuild |
| Add a column with `std::now()` | only while the table is empty | `apply` looks, and rebuilds otherwise |

Every foreign key that Goodb writes on SQLite is named, also one added with its column
(`ADD COLUMN … CONSTRAINT "…_fkey" REFERENCES …`): that is what lets it be removed later.

So on SQLite:

- **`keep` of a reference, and `keep entity`, rebuild nothing** and can be scripted. So can the `drop` of a reference.
- A `keep` that also removes a `@unique` over several members is a rebuild, as any removal of a `unique` is.
- **`restore` of a reference is a rebuild**, and so is `restore entity` of an entity with references.

Because the removal of a foreign key is not documented, a later library may refuse it. A test MUST pin it on the library
in use, and `apply` MUST fall back to the rebuild when the statement is refused.

A database may hold the key under another name (SQLite cannot rename a constraint, so an earlier rename left the old one;
or the database was taken over by `baseline`). `apply` reads the table's `CREATE TABLE`, finds the key by its column and
target, and uses the name there, or rebuilds if it has none; a key that is not there is skipped. `script` cannot look: it
writes the name the files give, and where the table holds another, the statement fails and `-bail` stops with nothing of
the migration applied.

**The rebuild** follows the
[twelve steps](https://www.sqlite.org/lang_altertable.html#otheralter): foreign keys off **before** the transaction (the
pragma does nothing inside one), new table, copy, drop, rename, `foreign_key_check`, commit, foreign keys on.

`foreign_key_check` only **returns rows**: a commit after it succeeds with orphans in the table (verified). The tool MUST
check the rebuilt table and the tables that refer to it, and roll back with `ORM244` if any row comes back.

*Why not refuse*: a removed `@unique` or a restored reference would stop every SQLite user, who would then write the twelve
steps by hand. *Why with care*: in a probe, dropping a referenced table with foreign keys on **deleted the rows** of a child
with `ON DELETE CASCADE`, and `defer_foreign_keys` made the commit fail. Guards:

- the names of `unique`, keys and foreign keys are not compared: SQLite may hold an earlier one;
- before rebuilding, the real table is compared with the replayed schema: its columns with their types, defaults and
  collations, and the constraints in its `CREATE TABLE` text. Anything the files do not know means refuse (`ORM249`),
  because the rebuild would lose it;
- indexes and triggers of the table are read from `sqlite_schema` and created again; one that cannot be (it names a dropped
  column), or a view over the table, means refuse (`ORM249`) and roll back;
- foreign keys are turned on again in all cases.

### When `script` cannot

`script` refuses a migration that needs a rebuild (`ORM243`), naming the statement and the table: a script cannot know the
indexes and triggers, and would silently lose those made by hand. What the person can do:

1. apply that migration with `goodb migration apply`, and script again from the next one (`--from`);
2. or write the rebuild themselves, run it with the rest of the migration in their own tool, and record it with
   `goodb migration mark n --applied`, which verifies nothing.

For a **new** database, `apply` to an empty file does everything, and that file is what is shipped.

### What was left open, and how SQLite reads it

Where the text above did not decide, the reading that cannot lose anything was taken:

- **Every migration in a transaction runs with foreign keys off**, not only one that rebuilds: a `sql` block may rebuild a
  table by hand, and with them on its `DROP TABLE` would delete the rows that cascade from it. They are checked before the
  commit: a row without its parent refuses (`ORM244`), but for one that was there before the migration, in a table that
  nothing rebuilt. That row is known by its number, its table, its column and the table that it refers to: under a new
  name of one of these it counts as new, and refuses. So does any row of a table `WITHOUT ROWID`, which has no number.
  A `sql` `DELETE` that counts on `ON DELETE CASCADE` is refused, not done. A migration `without transaction` runs with
  them on.
- **A foreign key to a table that is not there refuses every migration in a transaction** (`ORM249`), also one that was so
  before it: every write to its table fails until it is mended, by hand or in a `sql` block of that migration.
- **A `drop` of a table is guarded as a rebuild is**: a column that the files do not have, or a view or a trigger of
  another table that refers to it, refuses (`ORM249`). A rebuild refuses such a trigger too.
- **A constraint that is dropped by name is checked**: what `DROP CONSTRAINT` took away must be that foreign key, or that
  `check`, and nothing else (no other rule, no `NOT NULL` of a column). Otherwise the statement is undone and the table
  rebuilt: SQLite takes the first constraint of a name, which may be another. A reference that is renamed keeps the name of
  its key, so two keys of one name need nothing made by hand. A script cannot rebuild, and stops there.
- **A constraint that is not found is not missing when the table holds something that was not understood**, as a key with
  `ON DELETE CASCADE`: the table would be rebuilt, which refuses it (`ORM249`). Dropping it in a `sql` block goes before.
- **`remove constraint` is never scripted** (`ORM243`): it removes what is there, which a script cannot look for.
- A rebuild keeps the row id of each row and the highest number that a `@generated` key has given. What `ANALYZE` measured
  is not kept.
- **The lock of a run** is the file `<database>.goodb-lock`, held open without sharing, which the system gives up with the
  process; it is left behind. A database in memory is locked within its process. `status` takes no lock. That the file is
  deleted during a run is not noticed: a second run could then begin, and two runs of a migration `without transaction`
  could both run it.
- **The history** is `goodb_migration_history`; under another name for its schema, `<name>_migration_history`. A table of
  that name that lacks its columns is refused (`ORM246`), also when it is empty.
- A table without a column is not created until a later statement gives it one.

## `baseline`

For a database that already has its tables: records the migrations up to `--through` (default: the first) as applied, without
running them, on either database. It refuses when the history is not empty or when a table or column of the **replayed
schema at that point** is missing; lists constraints it does not find by name, and foreign keys that are still on kept
columns (nothing will remove them: `remove constraint "…"` in a new migration does); does not compare types; and says that
data and `sql` statements in those files did not run. A kept table or column that is missing is listed and does not
refuse: a database made of a schema has none. A `unique` that the database folded into another is
[not looked for](#the-check-the-design-stands-on). A table that its policy does not hold is listed,
and so is a permissive policy that widens it ([041](../041-policies/spec.md)).

**Names from older versions of Goodb.** A database may hold a key or `unique` under another name than the files derive.
PostgreSQL SQL therefore looks a constraint up **by name, and a primary key, `unique` or foreign key also by kind and
columns** (as the key is today). A `check` has only its name: rename it once, with
`postgres::sql { ALTER TABLE … RENAME CONSTRAINT … }`, to the name the files derive. Two `unique`
constraints over the same columns, left by an earlier version, are both removed when the files have none left. One that a
foreign key depends on makes the removal fail (`2BP01`), under whatever name: the files never record as removed a rule
that is in force. A constraint is found by columns when it is over exactly as many as asked for, each name cut at 63
bytes as PostgreSQL cuts it. When the files remove one of two, the kept one is renamed only if the other name is not there;
otherwise only the removed one is dropped.

**What the lookup does not forgive.** A `check`, a `unique` or a key that the files rename or remove, and that the
database holds under no name and no columns that find it, makes the statement fail (`ORM251`): a rule that was meant to
go is not left behind in silence. A foreign key that `keep` removes, and `remove constraint "…"`, are "if it is there", also when the table that the key
referred to is gone.

**What PostgreSQL does not rename**, and nothing here does: the sequence behind a `@generated` column and an index made
by hand keep their names when the table is renamed.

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
| `ORM230` | Syntax | yes | `0003_x.goml(2,3): expected 'add', 'alter', 'keep', … but found 'delte'.` |
| `ORM231` | Two files with one number | yes | `0002_add_email and 0002_add_phone both have number 2. Run 'goodb migration rebase'.` |
| `ORM232` | Gap | yes | `There is no migration 3: 0002_add_email is followed by 0004_tidy.` |
| `ORM233` | Name twice | yes | `0002_add_phone and 0003_add_phone have one name. Rename the one that is not applied.` |
| `ORM234` | Lock and directory disagree | yes | `migrations.lock does not list 0003_tidy. Run 'goodb migration lock' to add it.` |
| `ORM235` | Stale hash (warning) | warning | `0003_tidy changed since its line was written. Run 'goodb migration lock'.` |
| `ORM236` | Statement does not fit the schema at that point | yes | `0004_x.goml(3): Customer has no member 'fax'; 0002_add_email dropped it at line 6.` `0005_y.goml(2): Order.coupon still refers to Coupon; keep or drop it first.` |
| `ORM237` | `todo` left | yes | `0005_key.goml(7): write what this has to do, in place of 'todo'.` |
| `ORM238` | `sql` block: no end, databases disagree, or transaction statement | yes | `0005_x.goml(2): postgres and sqlite read this block to different ends. Write postgres::sql and sqlite::sql.` |
| `ORM239` | Data statement does not compile (same checks as a mutation) | yes | `0006_x.goml(4): 'c.phone' is a String; 3 is not.` |
| `ORM240` | Applied migration changed | tool | `add_email was applied with another content. Restore the file; write a new migration for the change.` |
| `ORM241` | Applied migration without a file | tool | `The database has 'add_fax', which no file has: it is ahead of this directory.` |
| `ORM242` | This database's order does not replay | tool | `This database has add_email before add_phone, and in that order 'add_phone' adds a column that exists. If the database has what add_phone does …` |
| `ORM243` | No SQL for this database | tool | `0005_key: 'declare' has nothing to run on sqlite.` `0006_back(3): 'restore coupon' rebuilds "app.order", which a script cannot do.` |
| `ORM244` | Existing rows refuse | tool | `0003_x was not applied: "app"."customer" has rows with no "phone". SELECT * FROM … WHERE "phone" IS NULL;` `0006_back was not applied: "app"."order" has rows whose "coupon_id" matches no row of "app"."coupon". SELECT child.* FROM …` |
| `ORM245` | `drop` without `--allow-destructive` | tool | `0004_x drops column "fax". Run again with --allow-destructive.` |
| `ORM246` | History of an older shape | tool | `"public".goodb_migration_history is that of an earlier version. Drop it and run 'goodb migration baseline'.` |
| `ORM247` | `without transaction` rules | yes | `0007_idx.goml(3): one statement in each sql block of a migration without a transaction.` |
| `ORM248` | Newer language | yes | `These migrations need goodb-migrations 2; this is 1. Update Goodb.` |
| `ORM249` | SQLite: a rebuild or a drop would lose or break something | tool | `"app.customer" has a column "legacy_ref" that no migration declares; rebuilding would lose it.` |
| `ORM250` | `baseline` or `mark` refused | tool | `add_email is already recorded: a baseline is for a database without history.` |
| `ORM251` | A statement failed when applied, for a reason no other code names | tool | `0003_x was not applied: 0003_x.goml(4) failed with 42P07: relation "app.item_code_idx" already exists. SQL: CREATE INDEX … Applied before it: 0002_y.` |
| `ORM554` | A table without the policy of its entity | tool | `"app"."brand" is not held by the policy "brand_policy" of the schema.` ([049](../049-module-references/spec.md)) |
| `ORM574` | An index that the database lacks or has as another one | tool | `"app"."item" does not have the index "item_code_idx" as the migrations have it: there is no such index. Run: CREATE INDEX …` ([063](../063-indexes/spec.md)) |
| `ORM575` | An adopted index that is not there as said | tool | `0003_x was not applied: the database does not have what it adopts: …` ([063](../063-indexes/spec.md)) |

**The build** reads the migrations when the project lists them, as it does schemas:
`<AdditionalFiles Include="migrations/*.goml;migrations/migrations.lock" />`, once the lock is there: a path that is
listed and missing fails the build before the first `create`. It reports what the files alone can show (the
"yes" rows). A project that uses the packages (032) lists nothing: the build targets of `Goodb.SourceGeneration` add
`migrations/*.goml` and the lock, as they add `**/*.goql`. It does **not** fail because the schema differs from the replay: that is the normal state between editing a
schema and running `create`. For CI, `goodb migration status` reports drift.

## Editors

`.goml` joins the grammars of `tooling/grammar` (tree-sitter first, then TextMate), the VS Code extension and Zed:
statement words, annotations and types as in schemas, and the body of `sql` highlighted as SQL (a tree-sitter injection, an
embedded scope in TextMate). Highlighting of the end of a `sql` body may be approximate; the compiler is what decides.
`.gitattributes` maps `*.goml` as it maps `*.goql`.

## Stories

### 1. A first migration, and a second

Ana has this schema:

```goodbql
module shop;

entity Customer {
  id: Int @primary;
  mail: String @unique;
  notes: String?;
  fax: String?;
}
```

`goodb migration create --name create_shop` writes `migrations/0001_create_shop.goml` and the lock:

```goodbql
create module shop;

create entity Customer {
  id: Int @primary;
  mail: String @unique;
  notes: String?;
  fax: String?;
}
```

`goodb migration apply` creates the schema, the table and the history, and records `create_shop` with that SQL.

A week later `notes` and `fax` leave the schema, and `phone: String;` and `Order` arrive. `create` writes
`0002_orders.goml`:

```goodbql
module shop;

create entity Order {
  id: Int @primary;
  customer: Customer;
}

alter entity Customer {
  // Existing rows need a value, or make it optional: `phone: String?`.
  add phone: String = todo;
  keep notes;          // drop notes;
  keep fax;            // drop fax;
}
```

(Had the schema said `phone: String @default("");`, `create` would have written `add phone: String @default("");`, with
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

(`notes` was already optional and is no reference, so `keep notes` runs nothing.) `status` answers `UpToDate` and lists
`notes` as kept.

### 2. A rename with data moved

Bruno renames `mail` to `email` and moves the free-text `notes` into an entity `Note`. `create` cannot know either, and writes:

```goodbql
module shop;

create entity Note {
  id: Int @primary;
  customer: Customer;
  text: String;
}

alter entity Customer {
  // Is `email` the old `mail`? Then replace this block and what follows with:  rename mail to email;
  // One value cannot fill a unique member: fill it, then require it.
  add email: String? @unique;
  keep mail;
}

todo;

alter entity Customer { alter email: String @unique; }
```

(`notes` is kept already, so it is not mentioned again.) Bruno edits:

```goodbql
module shop;

create entity Note {
  id: Int @primary;
  customer: Customer;
  text: String;
}

alter entity Customer {
  rename mail to email;
}

postgres::sql {
  INSERT INTO shop.note (id, customer_id, text)
  SELECT id, id, notes FROM shop.customer WHERE notes IS NOT NULL;
}
sqlite::sql {
  INSERT INTO "shop.note" (id, customer_id, text)
  SELECT id, id, notes FROM "shop.customer" WHERE notes IS NOT NULL;
}
```

`apply` renames the column and its constraint (`customer_mail_key` → `customer_email_key`) and copies the text, in one
transaction. The `notes` column is still there. Two weeks later, when nothing has been missed, Bruno writes
`0004_drop_notes.goml` by hand:

```goodbql
module shop;
alter entity Customer { drop notes; }
```

and applies it with `--allow-destructive`. (Story 1 ends at `0002`, this one adds `0003` and `0004`.)

### 3. Two branches that meet

`main` is at `0004_drop_notes`. Carla and Davi each start a branch there and run `create`:

```goodbql
# Carla: migrations/0005_add_mobile.goml        # Davi: migrations/0005_add_nickname.goml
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

### 4. A reference that is kept, and comes back

Elena's shop has `Order.coupon: Coupon?`. Both `coupon` and `Coupon` leave the schema, and `create` writes:

```goodbql
module shop;

alter entity Order {
  // The foreign key of "coupon_id" goes; the column and its data stay.
  keep coupon;        // drop coupon;
}

keep entity Coupon;   // drop entity Coupon;
```

`apply` drops the foreign key, on SQLite too without rebuilding anything. A coupon can now be deleted although old orders
hold its id. Months later both return to the schema; `create` writes `restore entity Coupon;` and, in `Order`,
`restore coupon: Coupon?;` under the warning with its query. `apply` fails with `ORM244`: some orders refer to coupons that
were deleted meanwhile. Elena adds, above the `restore`, a `sql` block per database that sets those `coupon_id` to `NULL`,
and applies again. (`restore` of a reference rebuilds `shop.order` on SQLite: `apply` does it, `script` would not.)

Had she wanted `Coupon` gone for good, `drop entity Coupon;` alone would do: the kept `coupon_id` has no key that could
stop it, and stays, with its numbers, until a `drop coupon;`.

## What stays of `Goodb.Migrations`

| Piece today | Fate |
| --- | --- |
| `SchemaDiffer` | **Replaced**: it compares database snapshots and returns operations. The new comparison is between two models and returns **statements**. Its rules (order of drops, names that change hands, `PassedOn`) move there and into SQL generation |
| `DeclaredConstraints` | Its folding rules are written again over the lowered model (C); removed in H |
| `PostgreSqlNames` | **Replaced** by the generator's `ConstraintNames` (C) |
| `QualifiedTableName` | **Removed** (H): only the removed code used it |
| Neutral operations (`MigrationOperation`) | **Replaced** by `DatabaseChange` (`Goodb.Migrations/Changes`), internal, as the step between a statement and SQL; the public types are removed (H) |
| DDL renderers (PostgreSQL, SQLite) | **Replaced** by the SQL of each `DatabaseChange` (`Changes`), over the generator's renderers; the SQLite rebuild is new. Removed in H |
| A changed primary key | Generated today (`DROP` and `ADD`); becomes `declare` |
| `MigrationRunner` | **Replaced** by `MigrationApplier`, of the same shape (refuse, lock, one transaction per migration, report what was applied), around names. Removed in H |
| Database lock (`LockSchemaAsync`) | **Stays**; the new `apply` holds the same lock for its whole run |
| Baseline and `PostgreSqlCatalog` | **Replaced** by `MigrationRecorder` and a lookup of tables for each database (`--through`, SQLite). Removed in H |
| Foreign-key orphan message | **Stays**, one case of `ORM244` |
| `MigrationArtifact`, `MigrationJson`, `MigrationChain` (parent hash, post snapshot) | **Removed**, no converter |
| `goodb_migration_history` | `"goodb"."migration_history"`, of a new shape |
| `IMigrationStore` (nothing implements it) and `MigrationRecord` (the history reads it) in `Abstractions` | Removed |
| `SchemaSnapshot` in generated code | **Stays**, and gains the text of the `.goql` files and the naming convention, so that the compiled project can be compared with the replay |

Before H `goodb migration create` wrote JSON artifacts. The owner's decision is that there are none to keep. A database made from them is taken over by
`baseline` (`ORM246` says so).

## What the present engine does badly

| Today | Answered by |
| --- | --- |
| A change made by hand leaves `status` in `Drift` for ever | [`declare`](#declare) with `run {}`, or with SQL and `migration mark`; a column that passes to another member by [`rename`](#rename) or a `todo` |
| `status` waits, without a limit, for the schema lock during an `apply` (in `main`, only while there is no history table) | `status` only reads: [Commands](#commands) |
| An `apply` that fails names the migration and not the statement | `ORM251`, and `ORM244` |
| A file with `{}` gave `Value cannot be null` without its name (corrected) | [Every error about a file names it](#errors) |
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
| Removal | asks; proposes drop | drops, with a warning | drops; lint fails | hand-written | **never drops** | `keep`; `drop` only by a person | The owner's rule. Unlike `SchemaUpdate`, what stays is listed and loses `NOT NULL` and its foreign keys |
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

- **FR-001** Migrations MUST be `.goml` files in the grammar above, sharing the schema's lexer and member parser.
- **FR-002** Replaying a directory MUST need no database, no compiled project and no network.
- **FR-003** `create` MUST compare as in [the check](#the-check-the-design-stands-on), and a second `create` right after MUST write nothing.
- **FR-004** No SQL that deletes a column, table or schema may come from anything but `drop`; a SQLite rebuild MUST keep every column, index and trigger, or refuse.
- **FR-005** A kept required column MUST lose `NOT NULL`, a kept reference and a kept entity their foreign keys; `status`
  MUST list what is kept.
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

## Phases

Each piece lands on `main` by itself with everything green. Until H the `goodb` command kept the JSON engine, and the new
one was reached by tests alone, so no piece left a user with half a tool. **L came last** (K landed with the typed literals, `ORM270` to `ORM274`);
[what the authors of the others needed](#piece-a) follows the table.

| Piece | What lands | Needs | Replaces in the present code | Proof |
| --- | --- | --- | --- | --- |
| A | `Goodb.Language`, also compiled into the generator: parsers, expressions, diagnostics, SQL, naming, the schema rules and the lowering of an entity to a table; `//` comments | — | Moves | Generated output is byte-identical; `verify.sh` passes |
| C | `Goodb.Migrations` references the library: lowering of a model to tables for any source of the model, with the folded constraints | A | `DdlTypeMap`, `PostgreSqlNames`, the key and foreign key clauses of `MigrationDdlRendererBase`, the rewriting of checks in the generator's `SqliteRenderer` | Same catalog from `CREATE TABLE` on both databases |
| D | Migration parser and `sql` scanner | A | — | The scanner table; every error with its location |
| E | Replay, reading the lock, `ORM231`–`ORM237`, `ORM248`, the build reading `.goml`, the snapshot carrying the `.goql` text | C, D | — | Replaying hand-written files gives each schema of the repository |
| F | `create`, writing the lock and `migration lock`, as a library | E | `SchemaDiffer` (not removed yet) | The "What `create` writes" table, one test per row |
| G | Operations to SQL on PostgreSQL, the new history, `apply`, `status`, `script`, `baseline`, `mark`, as a library. A failed statement names the migration; `status` only reads | E | `MigrationRunner`, `History/`, `Baseline/`, `PostgreSqlMigrationDdl` (beside them until H) | Catalog equals `EnsureCreated`; rows survive |
| I | SQL, `apply` and `script` on SQLite, in place where it can be and with the rebuild where not | G | `SqliteMigrationDdl` (beside it until H) | Each row of [the SQLite table](#sqlite), the statement SQLite does not document first; every refusal of the rebuild; cascading children survive |
| J | `rebase`, as a library | F | — | Story 3 with a real Git repository |
| H | **Done.** The switch: the commands use the new engine; guides rewritten | F, G, I, J | Removes `SchemaDiffer`, `DeclaredConstraints`, `MigrationArtifact`, `MigrationJson`, `MigrationChain`, both present renderers, the types of `Abstractions.Migrations` that only they use, and from the public snapshot `ColumnSnapshot.Default` and `ConstraintSnapshot.SqliteCheckSql`; `dry-run` | Stories 1, 2 and 4; `tooling/packaging/verify.sh` |
| K | Literals of dates, times and `Uuid` in `where` (no change outside of the compiler of units) | A | The refusal behind `ORM065` for those types | A filter by each finds the row a parameter finds |
| L | **Second phase**: data statements, `ORM239` | E, G, I, K | — | A row written by a migration is found by a query, per type and database |
| M | Grammars and editor support for `.goml` | D | — | `tooling/grammar` fixtures |

**I is done**: `Translation/Sqlite`, `Changes/Sqlite` and `Applying/Sqlite` of `Goodb.Migrations`, beside
`SqliteMigrationDdl`, which H removed with the rest of the JSON engine. What it left is in the [plan](plan.md#the-databases-behind-the-ports).

**G is done**, in two halves. The second makes the steps of the replay into operations (`Goodb.Migrations/Translation`),
from the states around each statement, and adds `status`, `baseline`, `mark` and the check of the order of a database.
Statements that only make sense together, as two entities that exchange their tables, run as one; so does a state that
no database takes, as a table with two keys, which a later statement of the file takes away. A constraint that names a
member twice is refused at its statement (`ORM036`). A module that is
created gets its database schema at once; a schema that `alter @schema` empties stays.

**For G**: a `sql` block goes to the server as it is. Npgsql splits the text of a command at each `;` before it sends it, and
may not know the body of a `BEGIN ATOMIC` function: a test sends one.

**For F**: `create` makes statements that stand in no file, while `ChangeStatement` has a `Location`. Decide there whether
it writes text and parses it back, which also proves that what it writes can be read.

**In parallel**: A from the start. C, D and K after A. F and G after E. J and I do not need each other, nor does M need
anything after D. L may come before or after H.

**Packaging** (032): from piece C `Goodb.Migrations` depends on `Goodb.Language`, so that is one more package, listed in
032 and checked by `verify.sh`. The generator package carries the sources compiled in and gains no dependency. The tool
gains a reference to `Goodb.Provider.Sqlite` in H.

**For every piece**: test first; behaviour of a database is proved on the real PostgreSQL and SQLite, in
`tests/Goodb.Providers.ConformanceTests`; no new public type beyond those named; a new diagnostic goes into
`AnalyzerReleases.Unshipped.md`. Paths below were checked on 2026-12-25 against `main`, piece A
included. `SG` is `src/Goodb.SourceGeneration`, `GL` is `src/Goodb.Language`.

### Piece A

**It is done.** C, D and E start from it.

**The project.** `GL/Goodb.Language.csproj`: `net10.0`, `IsPackable=false` (C makes it a package), no Roslyn and no
package. `SG` compiles the same files, as `netstandard2.0`, with
`<Compile Include="../Goodb.Language/**/*.cs" …/>` and no project reference, so **everything in `GL` must compile as
`netstandard2.0`**. `InternalsVisibleTo`: `Goodb.Language.Tests`,
`Goodb.Providers.ConformanceTests` (which refers to the library), `Goodb.Migrations` and `Goodb.Tool`. The library and
`tests/Goodb.Language.Tests` are in `Goodb.slnx`.

**Moves**: files keep their names, their folders and their namespaces (`Goodb.SourceGeneration.…`).

| From `SG` to `GL` | |
| --- | --- |
| `Parsing/` (with `Annotations/`), `Expressions/`, `Diagnostics/` | whole |
| `Ir/` (with `Dialects/`) | but `DialectSwitch.cs`, which writes C# and goes to `SG/Emit/` |
| `Schema/` | but `EntityEmitter.cs`, `EntityBindingEmitter.cs` and `SchemaSnapshotEmitter.cs` |
| `Emit/` | `NamingConvention.cs`, `EmitHelpers.cs` (less `SourceWriter`), `GeneratedName.cs`, `StableHash.cs`, `ProjectFolders.cs` |

`Command/`, `Query/`, `Groups/`, `GoodbGenerator.cs` and the `AnalyzerReleases` files stay, and so does
`Emit/LiteralValue.cs`, which writes the C# of a literal: the library only says whether a text is of a type. What the front end took from
C# came with it: C#'s naming rules (`Emit/CSharpLexicalRules.cs`, held against Roslyn's by a test), `GeneratorConfig`.

**Types that are new** (all internal): `TableLowering.BuildCreateTable` (from `EntityBindingEmitter`);
`SchemaReader.Read(string filePath, string text, NamingConvention convention)`, which gives a validated `SchemaModel`;
`ReservedNames`; the library's own `DiagnosticDescriptor`, `DiagnosticSeverity`, `TextSpan`, `LinePosition` and
`LinePositionSpan`, under Roslyn's names, which `SG/Reporting/RoslynDiagnostics.cs` translates. Roslyn's release tracking
no longer sees the descriptors: a test holds the `AnalyzerReleases` files against them.

**Must not change.** Every generated file, byte for byte; every diagnostic's id, message, severity, location and order; the
tracking names and the cacheability of the pipeline; `GoodbGenerator` as the only public type; the generator package, one
assembly with no dependency.

**Tests.** The suites pass with no `.verified` file changed. In `Goodb.Language.Tests`, which refers to the library alone:
the release files against the descriptors, `//` comments, the reading of the schemas of the repository.
`tooling/packaging/verify.sh`.

### Piece C

**What it does.** `GL/Schema/DatabaseLowering.cs`:
`DatabaseTables Lower(IReadOnlyList<SchemaModel> modules, NamingConvention convention)`, with
`DatabaseTables(IReadOnlyList<CreateSchemaStatement> Schemas, IReadOnlyList<CreateTableStatement> Tables)`. The generator
and the replay (E) both go through it. It fills `CreateTableStatement.Entity`. The generator calls it with **one schema** for
the bindings of a file, which are emitted per file and must stay so, and with all of them only for the snapshot.

**Folding.** `Lower` does what the generator does today (`TableConstraints`: the first two
[rules](#the-check-the-design-stands-on)), so that nothing generated changes: several `unique` of different names over the
same columns all stay in the table. Which of them PostgreSQL keeps is a separate question,
`FoldedConstraints.KeptByPostgreSql(CreateTableStatement table)` in `GL/Schema/`, which G and `baseline` ask.

**Changes** (from the review of `fix/check-findings`):

- `ConstraintDef` carries `CheckCondition? Condition` in place of `CheckSql` and `SqliteCheckSql`, and **each renderer writes
  its own text**. `abstract record CheckCondition`, in `GL/Ir/`:

  | Record | Annotation | Written by |
  | --- | --- | --- |
  | `ExpressionCondition(SqlExpr Expression)` | `@check` | `CheckSqlWriter` |
  | `BoundCondition(ColumnExpr Column, EquatableArray<Bound> Bounds)`, with `Bound(ComparisonOperator Operator, string Literal)` | `@min`, `@max`, `@minx`, `@maxx`, `@range` | `Ir/Dialects/BoundCheckSqlWriter.cs` |
  | `OneOfCondition(ColumnExpr Column, EquatableArray<ConstraintArg> Values)` | `@one_of` | the same |
  | `LengthCondition(ColumnExpr Column, ComparisonOperator Operator, string Length)` | `@length`, `@min_length`, `@max_length` | the same |
  | `PatternCondition(string Pattern)` | `@regex` | the renderer |

  `Literal` and `Values` are **as written in the schema**, not SQL: each dialect formats them by `Column.Type`. The bounds,
  lists and lengths are **not** passed through `CheckSqlWriter`: their text today is built in
  `TableLowering` (`IN (a, b)`, `-5`, `length(…)`) and stays as it is. A renderer gives the condition alone, without the
  constraint's name, by `string CheckCondition(ConstraintDef constraint)` on `ISqlDialectRenderer`;
  `TableConstraints.IsSame` compares PostgreSQL's, not the records.
- Before the rest: `CheckSqlWriter` goes beside the dialects (`Ir/Dialects/`), and what it needs from one is **one small
  strategy**, `ICheckSqlDialect`, in place of a `Func` and the fixed `PostgreSqlArithmetic` and `PostgreSqlRenderer`:
  `string? StatedType(ArithmeticExpr)`, `string? StatedType(NegateExpr)` (the SQL name of the type to state) and
  `string ComparedWhole(string sql, ComparedWholeExpr whole)`. Implementations: `PostgreSqlCheckSql`, and
  `SqliteDefinedCheckSql`, which states what PostgreSQL does and compares as SQLite does.
- `ISqlDialectRenderer.DynamicPlaceholderExpr` gives C#, which a renderer of the library need not know: it goes to `SG/Emit/`,
  chosen by dialect.
- `ICheckSqlDialect` gains what the rewriting did: the literals of dates and times, and the conversion of a column or a
  literal to `numeric` or `real` (the quoted long numbers included). The renderer's implementation is `SqliteCheckSql`;
  the SQLite text of every check stays byte for byte what it is. That text depends on the **whole** check, not on each
  comparison: `@check(n == x)` gives `CAST("n" AS double precision) = "x"`, and `@check(a + b == d && n == x)` gives
  `… AND CAST("n" AS REAL) = "x"` for the same comparison. So the strategy is made per check, knowing whether the check
  has a conversion that the rewriting could not reach: to a `Decimal` or a `Float`, of an operand that is not **directly**
  a column or a literal (`SqliteRenderer.RewritesDefined`; a column in parentheses counts), as `CheckDefinition.Texts`
  finds today.
  `ForSqlite` and `ComparedWholePattern` go. `BareLiterals`
  **stays**: it also rewrites the defaults (`RenderFilled`, `RenderColumnDefault`), which are still PostgreSQL text.
- `ColumnExpr(string? Alias, string Column, GoodbType Type)` carries its type; `PostgreSqlArithmetic` loses the dictionary
  by column name.
- The map from a type to its SQL name exists **once per dialect**, in that renderer. `Goodb.Migrations` asks it;
  `MigrationDdl/DdlTypeMap.cs` is deleted; the test of the types of the JSON engine stays.
- `PRIMARY KEY (…)`, `UNIQUE (…)` and `FOREIGN KEY (…) REFERENCES …` are written in one place in `GL/Ir/Dialects/`, used by the
  renderers and by `MigrationDdlRendererBase`. The **check** text of the old renderers, with its rewriting for SQLite,
  stays as it is until H: it starts from the text in a snapshot, which has no types.
- `Goodb.Migrations/PostgreSqlNames.cs` is deleted: it uses `Rune`, which `netstandard2.0` lacks, and `ConstraintNames`
  already has `AsStored` and `OfColumnKey`. `Fits` goes there, and `Goodb.Migrations` uses it; `NameLimitParityTests`, in
  the generator's tests, gets names of more than 63 bytes in several alphabets and shows that both cut alike before the old
  file goes. `ColumnDefaults` is already in
  the library.
- `SchemaSnapshotEmitter` takes `CheckSql` from PostgreSQL's condition, and for a `@regex` the **pattern**, as today. It fills `ConstraintSnapshot.SqliteCheckSql` exactly
  when and as today (the conversion described above, with date and time literals as the
  neutral text writes them), because the JSON engine rewrites it until H. It is the one use left of
  `SqliteDefinedCheckSql`.
- `Goodb.Migrations.csproj` references `GL`; `GL` becomes packable, listed in 032 and in `tooling/packaging/verify.sh`.

`QualifiedTableName`, `DeclaredConstraints` and the operations stayed where they were until H.

**Public types**: none new. **Must not change**: the generated code byte for byte (snapshot included) and the cacheability of
the pipeline; the SQL of the JSON
engine; the hashes of existing artifacts; the public API of `Goodb.Migrations` and `Goodb.Abstractions`.

**Tests.** For every schema of the repository, `Lower` and the renderer give the statements the generated bindings run.
On both real databases: those statements give the same catalog as `EnsureCreated`, and each form of check (dates, times,
computed and parenthesised wholes compared as `Decimal`, `Float` and `Double`, literals with more digits than a `double`) refuses and accepts
the same rows as before; the SQLite text of the two checks above. Folding: one test per bullet of the check section. The migration suites unchanged; `verify.sh`.

### Piece D

**Files**, in `GL/Parsing/`: `Migrations/MigrationParser.cs`, `Migrations/MigrationFile.cs` (the syntax tree),
`Migrations/SqlBlockScanner.cs`; `MemberParser.cs`, taken out of `SchemaParser.cs` so that both read members, types and
annotations; `Lexer.cs` (one token for the body of `sql`; `//` came with A). `GL/Diagnostics/`: `ORM230`, `ORM238`, `ORM247`.

**Types** (internal):

- `MigrationParser.Parse(string path, string text)` returns
  `MigrationFile(string Path, bool WithoutTransaction, EquatableArray<ChangeStatement> Statements, EquatableArray<DiagnosticInfo> Diagnostics)`.
- `ChangeStatement(LocationInfo Location)`, abstract: `ModuleScope`, `CreateModule`, `CreateEntity`, `AlterModule`,
  `AlterEntity`, `RenameModule`, `RenameEntity`, `KeepDeclaration`, `RestoreDeclaration`, `DropDeclaration` (the last three
  with a `DeclarationKind` of module or entity), `Declare`, `SqlBlock(Dialects, Body)`, `Todo`. Those that change the
  schema are `StructuralStatement`s, which `declare` holds; `SqlBlock` and `Todo` are `RunStatement`s, which `run` holds.
  `Dialects` is `[Flags] enum SqlDialects { PostgreSql = 1, Sqlite = 2 }` (an enum cannot go into
  `EquatableArray`).
- `MemberChange(LocationInfo Location)`, abstract: `AddMember`, `AlterMember`, `RestoreMember`, `RenameMember`,
  `KeepMember`, `DropMember`, `AddEntityAnnotation`, `RemovePrimary`, `RemoveUnique`, `RemoveCheck`, `RemoveTable`,
  `RemoveConstraintByName`.
- `MigrationMember`: the `ValueMember` or `ReferenceMember` that the schema parser makes, and `ExistingRowsFill?` for
  `= value`: `GivenFill`, which holds the `MemberDefault` that `@default` makes, or `UndecidedFill` for `todo`
  (`Parsing/MemberFill.cs` is something else).
- `MigrationFile.IsValid`: a statement or a member that cannot be read is not in the tree, so the tree of a file with an
  error is not all of it.
- `SqlBlockScanner.FindEnd(string text, int openBrace, SqlDialects dialects)`
  returns `SqlBlockEnd(int? CloseBrace, string? Problem, int StatementCount)`.

**Rules that are easy to miss.** The lexer reads the whole file at once and a `sql` body is not GoodbQL: it asks the
scanner for the end and emits one token. `sql {` and `database::sql {` begin a block; `sql {` anywhere but after `entity`, `module` or a
`.`: `create entity sql {` is an entity, `sql: String;` a member. So a `;` forgotten before a block is one error, and the
SQL is not read as GoodbQL. A constraint annotation may be repeated on a member here
(no `ORM107`). Collections of entities are refused. `insert`, `update` and `delete` are [data statements](#data-statements). The
parser records `todo`; reporting it (`ORM237`) is E's. `ORM247` is the parser's: only `sql` blocks without a transaction,
one statement in each. `@schema` or `@table` given and removed by one
statement is `ORM230`. A parser error does not stop at the first statement.

**Must not change**: what any `.goql` file gives.

**Tests.** `Goodb.Language.Tests`: each production of [the grammar](#grammar); every migration in this text parses; the
scanner, each row of its table for each dialect, the two disagreement examples, unterminated forms at their line; every
diagnostic with line and column. Conformance:
a body with each quoting form, cut by the scanner, runs unchanged on the database it names.

### Piece E

**Files.**

| File | Holds |
| --- | --- |
| `GL/Migrations/Files/MigrationSet.cs` | The files in order, given as paths and texts (the analyzer forbids `File` and `Directory`, `RS1035`; `Goodb.Migrations` reads the disk); `ORM231`–`ORM233`. `Replayable` is what a replay starts from: null while the order, the version of the language or the convention is not known, and then nothing is replayed |
| `GL/Migrations/Files/MigrationLock.cs`, `MigrationHash.cs` | Reading the lock; the hash; `ORM234`, `ORM235`, `ORM248` |
| `GL/Replay/MigrationReplay.cs` | Applying statements to a model; `ORM236`, `ORM237` |
| `GL/Replay/SchemaState.cs` | The replayed schema, kept things included |
| `GL/Replay/ReplayedSchemaRules.cs` | Every rule of a schema, at once: `SchemaValidator`, `EntityDeclarations` (tables), `RelationNameRules` (`ORM032`), `ColumnNameRules` |
| `src/Goodb.Tool/CompiledSchema/ProjectSchema.cs` | Until H, a snapshot without tables is no schema, as today: the JSON engine would read it as "drop everything" |
| `GL/Diagnostics/` | `ORM231`–`ORM237`, `ORM248` |
| `SG/GoodbGenerator.cs` | Reads `.goml` and `migrations.lock` from `AdditionalFiles`, in a branch of its own, and reports |
| `SG/build/Goodb.SourceGeneration.targets` | Adds `migrations/*.goml` and the lock as it adds `.goql` (with `Watch` and `UpToDateCheckInput`); `GoodbMigrationChecks` as a `CompilerVisibleProperty`, `false` turns the whole branch off |
| `SG/Schema/SchemaSnapshotEmitter.cs` | Emits the sources |
| `src/Goodb.Abstractions/Migrations/SchemaSnapshot.cs`, `SchemaSnapshotRegistry.cs` | The sources, added up over assemblies |

**Public types** (`Goodb.Abstractions.Migrations`): `record SchemaSource(string Path, string Text, string NamingConvention)`
(`snake_case` or `verbatim`, per file, since assemblies that add up may disagree: `ORM234`), and on `SchemaSnapshot` one
`init` property, `IReadOnlyList<SchemaSource> Sources` (empty by default), `[JsonIgnore]`. `Path` is relative to the
project folder, with `/`: nothing of the machine goes into the assembly. A project with `.goql` files and no table registers a snapshot
too, so that "everything was kept" can be compared.

**Internal types**: `MigrationReplay.Run(IReadOnlyList<MigrationFile> files, NamingConvention convention)` returns
`ReplayResult(SchemaState Final, IReadOnlyList<ReplayStep> Steps, IReadOnlyList<DiagnosticInfo> Diagnostics)`;
`abstract record ReplayStep(MigrationFile File, ChangeStatement Statement, SchemaState Before, SchemaState After)`, which
G turns into operations. An `alter entity` gives one step for each thing it does, in order, each with the states around it:
`TableStep` for its `@table`, then a `MemberStep` with its `Change` for each change of the block (the steps of one block
share their `Statement`). Every other statement is one `StatementStep`; so is a `declare`, and `module x;` is none. A
refused statement gives none. The state between two changes of a block need not lower: two members that exchange their
columns share one until the second change, so what spans changes (that exchange, a `rename` with its `alter`, a `remove`
and an `add` of one constraint) is read from the state before the first and after the last; `SchemaState(IReadOnlyList<SchemaModel> Modules, IReadOnlyList<KeptColumn> Columns, IReadOnlyList<KeptEntity> Entities, IReadOnlyList<KeptModule> KeptModules)`; `KeptModule(string Name, string? Schema, string Since)`;
`KeptColumn` (module, entity, member, column, type, `MemberDefault?` and whether it is a `@concurrency` member, which give
the default that stays; `KeptTarget?`; the name of the `unique` over it alone, if one stays; the migration that kept it);
`KeptTarget(string? Entity, string Name)`, absent for a value member, its `Entity` absent once the target was dropped and its `Name`, without
module, kept, since a new entity of that name is not it; `KeptEntity`
(module, its `EntityModel`, a `KeptColumn` for **each of its references**, which holds the type frozen and the target, and
the migration). Kept things are not in `Modules`, and have no foreign key:
[Keep, restore, drop](#keep-restore-drop).

**Rules.** The replay takes files and a naming convention, nothing else (FR-002). It does not replay a set that holds a
file that is not `IsValid`: what is missing from its tree would be told as `ORM236` in the files after it. The `Schema` of
an entity in `SchemaState` is the one its own `@table` gives; that of the module stays with the module, and is applied when
the state is lowered, so that `alter module m @schema(…)`, `remove @schema` and a move to another module know which tables
move. The statement of a `ReplayStep` names its module and entity in full: which `module x;` was in force is not for G to
find again. It validates with `ReplayedSchemaRules`.
Those rules were written for one schema file: each diagnostic keeps its code and is **moved to the last statement that
touched the entity it is about**, or a target of it when the rule is about the target (a replayed module comes from many
files), and the names of kept things count: a new
constraint under the name of a kept `unique`, or of a constraint of a kept table, is `ORM032`. It lowers with
`DatabaseLowering`, at each data statement (L) and at the end; `drop entity` is
checked at its statement. The hash is SHA-256 of the UTF-8 of the text without a byte order mark and with LF, written
`sha256:` and 64 lower-case digits; a migration is UTF-8. The lock is `goodb-migrations 1 naming=snake_case` and then
`name sha256:… 1` per line. The last field is a version of the language up to the current one: a line of an older version
stays valid. A directory is read without the project; `MigrationSet.ConventionProblem` compares it with the convention of
one, which the build knows from its configuration and the tool from each `SchemaSource`. A file name that is none is
`ORM234`, and then no gap is told, which that file may fill. A missing lock beside `.goml` files is `ORM234`; no migrations at all is no error.

**Must not change**: generated output for a project without migrations, except the snapshot's sources (read
that `.verified` diff line by line); the hashes and content of JSON artifacts; `goodb` commands.

**Tests.** `Goodb.Language.Tests`: hand-written migrations for each schema of the repository replay to the same lowered
tables as the schema; every row of [Keep, restore, drop](#keep-restore-drop), of the `ORM236` cases and of
[the errors](#errors) this piece owns, with file, line and column; the hash with CRLF and a byte order mark. Generator
tests: diagnostics from `AdditionalFiles`, the property that turns them off, cacheability (an edit of a unit does not
replay). `Goodb.Migrations.Tests`: artifacts keep their hashes with the new property; two assemblies add their sources.
`verify.sh` with a project that has migrations and lists nothing.

### Piece F

`create` and `migration lock` as a library in `Goodb.Migrations.Authoring`, reached by tests alone until piece H. What the
table of [What `create` writes](#what-create-writes) leaves open, as built:

- **One schema against another.** The last state of the replay is compared with the `.goql` files of the project, by the
  names of modules, entities and members, over what the lowering makes of each. The order of columns is not compared.
- **What is written as it is read.** A new entity or member restates what a scalar or an abstract entity says. The
  `@unique` or `@primary` over one value member is written on the member; those of a reference are annotations of its entity.
- **A change of the table** (`@table`, or `@schema` of the module) is a statement of its own, before anything that derives a
  name from it.
- **What cannot be written yet** (one column or one table for two things, a kept reference whose target was dropped) is a
  `todo;` under a comment that says what to write first. Nothing is written for that entity, for what refers to it while it
  is missing, or for what it still refers to. A later `create` writes the rest.
- **Modules that move** are written so that one that leaves a database schema comes before the one that takes it. One
  that cannot move stays, with its tables, for everything else that is written. Two entities whose names differ in case
  alone are refused (`ORM131`), and two tables that do are one table, as on SQLite.
- **`declare`** holds the changes of the members concerned, the constraints that name them, and, for a key, every live
  reference to it. Fills (`= todo`) are not written inside it.
- **A constraint over rows that exist** has the warning unless it is looser than one that was there, only has another name,
  or is over new optional columns alone. A bound is compared when both are numbers.
- **The rename that is suggested** is between a member gone and one added of one type and one optionality, as
  [story 1](#1-a-first-migration-and-a-second) has it: none between `notes: String?` and `phone: String`.
- **Also blocked**, each found by the chains of random schemas: a name of a constraint that a kept table or column holds; a
  module whose move to another database schema would put a table on a kept one; a key that something left unwritten still
  refers to; a reference that would come back to an entity without a key.
- **Order inside `declare`**: the references are let go of (`keep`, `keep entity`) before any key changes, since keeping one
  reads the key of its target. Names of another module than that of the block are written `module.Name`.
- **The check**, in the tests of `Goodb.Migrations`: over every schema of the repository, and over chains of random schemas,
  each file replays over the ones before it, and what then differs from the schema is what the file says it leaves.
- **The name** that is not given is `migration_NNNN`, with the number of the file. A name that is none, like one that is
  taken, is `ORM233`.
- **Refused**, with nothing written: a schema with errors; a lock that disagrees or is of a newer language; a convention
  other than that of the lock; a replay with any error, a `todo` left in an earlier file included. A stale hash is told and
  the line stays as it is. What is about to be written is read back and replayed first.
- **The two files.** Each is written beside its place and moved there; the migration first, never over a file, and it is
  taken away again if the lock cannot be replaced. A machine that stops between the two leaves a migration that the lock
  does not list (`ORM234`): keep it with `migration lock`, or delete it and run `create` again.
- **`--empty`** writes `module x;` with the first module that the migrations give, and an empty file when there is none yet.
- **`migration lock`** replaces the stale hashes in their lines and keeps every other byte. It adds the lines of files that
  come after all those of the lock, as one written by hand does. A lock that is missing, or that disagrees with the
  directory in more than that, is `ORM234` and is left as it is. For a lock that is missing the message says to restore the
  file from version control.

### Piece H

**It is done.** The commands of `goodb` are those of [Commands](#commands), and the JSON engine is gone with its tests.
What the sections above leave open, as built:

- **The tool reaches the libraries** by `InternalsVisibleTo Goodb.Tool`, in `Goodb.Migrations` and `Goodb.Language`.
- **`script` needs `--provider`**: it has no connection to tell the database by. A range with no migration is an error.
- **`--history-schema`** is the option for the schema of the history, on `apply`, `status`, `script`, `baseline` and `mark`.
- **`mark`** takes the migration before the options.
- **`mark` and `baseline`** refuse a SQLite file that is not there, and create none; a database in memory is refused too.
- **A folder that only has `.json` files** of an earlier version gets a warning.
- **A project whose assembly registers tables and no `.goql` text** was built before this feature and is refused by name.
- **Assemblies under different naming conventions** are `ORM234`, which the JSON engine accepted.
- **Cancellation** ends with exit code 130. It stops the build that `create`, `status` or `apply --project` started, also
  when the signal is sent to the tool alone. `apply` builds after the last migration: the `Applied:` lines say what stays.
- **The warnings of `apply`** are told before the first migration runs, so that a failure does not hide them.
- **A rebase that the file system stops half way** says what was renamed, and that running it again finishes.
