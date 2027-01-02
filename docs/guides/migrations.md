# Migrations

This guide goes from an empty folder to the second migration of a PostgreSQL database, and then says how the `goodb` tool
behaves.

You need the .NET 10 SDK and Docker (for the database of this guide). The `goodb` tool runs on the newest .NET of the
machine, so it also takes a project for .NET 11. Goodb is **alpha** pre-release software: the language and API still
change between versions.

## From An Empty Folder To The Second Migration

### 1. The Tool

Install `Goodb.Tool` from nuget.org as a pre-release:

```bash
dotnet tool install --global Goodb.Tool --prerelease
```

The .NET SDK says which folder to add to `PATH` when the folder of global tools is not there yet. Keep `Goodb.Tool` on
the same version as the Goodb packages referenced by your project; contributors testing local changes can pack it from
source ([Contribute](../contributing/index.md#packing-from-sources)).

### 2. A Project With A Schema

```bash
mkdir workshop
cd workshop
dotnet new console -o Planner
cd Planner
mkdir schema
dotnet add package Goodb.Abstractions --prerelease
dotnet add package Goodb.SourceGeneration --prerelease
```

A program that queries the database references a provider instead, such as `Goodb.Provider.PostgreSql` or
`Goodb.Provider.Sqlite`, which brings `Goodb.Abstractions` and `Goodb.SourceGeneration` transitively
([getting started](../getting-started.md)). Migrations do not need a provider package in the project.

Say which database the schema runs on, in a `<PropertyGroup>` of `Planner.csproj`
([what it takes](custom-types-and-database-features.md#the-databases-of-a-project)):

```xml
<GoodbDatabases>PostgreSql</GoodbDatabases>
```

Write `schema/planner.goql`:

```goql
module planner

entity Task {
  id: Int @primary
  title: String
}
```

### 3. A Database

```bash
docker run -d --name planner-db -e POSTGRES_PASSWORD=secret -p 5432:5432 postgres:17-alpine
export GOODB_DB="Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=secret"
```

The tool takes the connection string from `--connection` or from `GOODB_DB`. Wait a few seconds for the database to start.

### 4. The First Migration

```bash
goodb migration create --name init
goodb migration apply
goodb migration status
```

`create` builds the project and writes `migrations/0001_init.goml` and `migrations/migrations.lock`:

```goml
create module planner

create entity Task {
  id: Int @primary
  title: String
}
```

`apply` answers `Applied: 0001_init`; `status` answers `State: UpToDate`. Keep the `migrations` folder in version control.

### 5. The Second Migration

Change `schema/planner.goql`, adding an optional member:

```goql
module planner

entity Task {
  id: Int @primary
  title: String
  done: Bool?
}
```

```bash
goodb migration status
```

```text
State: Drift
Drift: 'goodb migration create' would write:
  module planner
  alter entity Task {
    add done: Bool?
  }
```

```bash
goodb migration create --name add_done
goodb migration script --provider postgres --from 2
goodb migration apply
goodb migration status
```

`create` writes `migrations/0002_add_done.goml`; `script` prints its SQL without touching the database; `apply` runs it, and
`status` answers `State: UpToDate`.

To throw the database of this guide away: `docker rm -f planner-db`. To remove the tool:
`dotnet tool uninstall --global Goodb.Tool`.

## The Commands

| Command | Does | Reads | Needs a database |
| --- | --- | --- | --- |
| `create [--name n] [--empty]` | Writes the next migration and its line of the lock | The project and the files | No |
| `apply [--allow-destructive]` | Runs what is pending | The files | Yes |
| `status [--check] [--strict]` | Says `UpToDate`, or each of `Pending`, `Drift` and `Diverged` that holds | The files, and the project for drift | For pending and diverged |
| `script --provider p [--from n] [--to n] [--allow-destructive]` | Writes the SQL for `postgres` or `sqlite` | The files | No |
| `rebase [--onto ref] [--move name]` | Numbers the migrations of a branch after those of another | The files and Git | No |
| `lock` | Writes the hashes of the files into the lock, and the lines of files added after the last | The files | No |
| `baseline [--through n]` | Records as applied, for a database that has its tables | The files | Yes |
| `mark <number or name> --applied \| --forget` | Records, or forgets, one migration without running it | The files | Yes |
| `mark --converted [--accept a,b]` | Records [converted files](#upgrading-syntax-in-applied-migrations) again | The files | Yes |

Every command is `goodb migration …` and takes `--migrations-dir`. `apply`, `status`, `script`, `baseline` and `mark` take
`--history-schema`. A machine that deploys needs the `migrations` folder and the tool, not the sources.
A command that a message tells to run repeats the two as they were given. It does not repeat `--connection`.

`apply`, `status`, `baseline` and `mark` work on PostgreSQL and on SQLite, told apart by the connection string
(`Data Source=app.db` is SQLite).

On PostgreSQL a statement of a migration takes as long as it needs. Put `Command Timeout=…`, in seconds, in the connection
string to limit it, and interrupt `apply` (Ctrl+C) to stop it.

### Finding The Project

```bash
goodb migration create --project ../Planner
goodb migration create --project Planner/Planner.csproj --configuration Release
goodb migration create --no-build
goodb migration baseline --project ../Planner --no-build
```

- Without `--project`, the tool reads the one `.csproj` of the current folder.
- It builds the project first, where it needs the schema. With `--no-build` it reads what an earlier build left: give the same `--configuration` and
  `--framework` as that build, and remember that a schema changed after it is not seen. To run several `goodb` commands
  at once over one project, build the project once first and pass `--no-build` to each command so concurrent builds do
  not contend over the same output files.
- Every command takes the four options. `create` and `status` build the project, and `apply` does when one of them is given,
  for the functions that the project declares. The others ask the project only which databases it is for (`GoodbDatabases`)
  and never build it, with or without `--no-build`.
- After an update of the packages of Goodb, build the project again before you use `--no-build`. When an
  earlier version built it, the tool refuses it and says which version that was. An older project that it refers to is
  named when it cannot be loaded.
- A project with several target frameworks needs `--framework`.
- When the build fails, the tool shows its errors and ends with the exit code of the build.

The tool loads the assembly of the project and runs its module initializers, which register the schema and the text of its
`.goql` files. It does not run its entry point. Module initializers that you wrote run too.

### Schemas In Libraries

The schema of the project and of every project and package it refers to, directly or not, add up to one schema, so entities
may be in a library. Each table has to be declared by one assembly. The schema of a project referenced with
`Private="false"`, which the build does not copy, is not read. The assemblies have to be built under one
`GoodbNamingConvention`: a folder of migrations has one, and a mix is `ORM234`.

### Where The Migrations Are

`--migrations-dir` is relative to the **current folder**, also when `--project` names another one, and is `migrations` by
default. So every command finds the same folder from the same place, with or without a project. Run the tool from the folder
that holds `migrations`, or name it. The build of a project checks the files of its own `migrations` folder.

## The Files

`migrations/0001_init.goml`, `0002_add_done.goml`, …, numbered without a gap, and `migrations.lock`, with one line per file.
`create` writes what it can in the Goodb Migration Language (`.goml`), and
you edit it as you need:

- `keep` for a member, entity or module that left the schema: the data stays. `drop` deletes it, and `apply` then asks for
  `--allow-destructive`.
- `rename` is not guessed. `create` writes an `add` and a `keep`, with the `rename` in a comment. The one that it writes is that
  of [a member that became a relation](#a-member-that-becomes-a-relation), where the column is the same.
- `todo` where only you know the answer, such as the value of a required member for the rows that exist. The build, `apply`
  and `script` refuse the file (`ORM237`) until it is replaced.
- `declare { … } run { … }` for a change that cannot be written, such as another type or key, or one already made by hand.
  Where it changes the type or the size of a column, the comment over it names each column that takes the new type, for
  each database: the copies of references, of collection tables, and of what refers to these are changed by your SQL only.

After editing a file, run `goodb migration lock`. A stale hash is a warning (`ORM235`). What protects an **applied** migration
is the hash in the history of the database: a changed one is refused (`ORM240`).

A breaking syntax upgrade rewrites applied files too: see
[Upgrading Syntax In Applied Migrations](#upgrading-syntax-in-applied-migrations).

`CRLF` and `LF` are the same for the hash and for `create`, so a checkout with other line ends is no change. The text of a
migration that is applied keeps the line ends of its file, which the warning `ORM530` tells of when they are inside a text.

`migration create --empty --name fill_titles` writes a file with the next number, to be written by hand. For a file that you
made yourself, with the next number in its name, `goodb migration lock` adds the line.

## External Entities

A migration declares an [external entity](custom-types-and-database-features.md#external-entities) with a statement that does nothing to the
database. The replay needs it, since a reference to it takes the type of its key.

<!-- example:goml
create module platform;
-->
```goml
external entity platform.Operator {
  id: Uuid @primary
  name: String
}
```

- `create` writes it when an external entity is new or changed. The whole entity is written again, not an `alter`.
- One whose **key changes** is written right before the `declare` that gives the references to it their new columns. Write
  no other statement between the two: it would make the foreign keys before their columns are there.
- A reference to it that leaves in the same migration, or an entity that has one, is written **before** the external
  entity: `keep` and `drop` take the columns of the key that is declared at that point. Where `create` cannot do so, as for a
  reference in the primary key of its own entity, or an entity that something else refers to until later, it takes two migrations.
  It writes what leaves, and a `todo` in place of the new key: take the `todo` away, and run `create` again for the key. References
  to that entity which are new, or stay, come with its key. Where that is not possible either, `create` refuses: take what
  leaves out of the schema first, run `create`, and then change the key.
- **Neither `external` nor `adopt` changes a column**, and a key that only becomes wider, as from `Int` to `Long`, is a new key here
  too. So the same holds for an entity that is adopted with a wider key, and for a reference to an entity of the project whose own
  key holds a reference to the external one.
- A reference that **stays** while such a key becomes wider has a column of yours, which nothing widens. `create` restates the reference in a
  `declare`, and its comment lists each column with its new type. Write the SQL: on PostgreSQL
  `ALTER TABLE … ALTER COLUMN … TYPE bigint`, and on SQLite, where an `Int` and a `Long` are one type, `sqlite::sql { SELECT 1; }`.
- A **kept** entity that comes back **without a reference** whose target has other key columns by now cannot be restored over
  them. `create` says so in a `todo`: write `alter entity X { drop reference }`, which deletes the kept column, or bring it
  back with the reference. One in the primary key of the entity is dropped in a `declare`, whose SQL takes the key away with it.
- An entity that **becomes external** is written the same way. The table stays, and the migrations no longer manage it.
- A **kept** entity that comes back as external needs no `restore entity`: the statement brings it back and runs nothing.
- `drop entity` of an external entity forgets it, and needs no `--allow-destructive`.
- An external entity that **becomes managed** is written `adopt entity module.Name { … }`. It runs nothing: as a
  `baseline`, it says that the database has what it says. A constraint that the table does not have is not created. Its
  policy is written after it, in an `alter entity` that makes it:
  [taking over a table with row level security](existing-databases.md#taking-over-a-table-that-has-row-level-security).
  An [index](types-and-constraints.md#indexes) that the external declaration did not have is written after it too, in an
  `alter entity` that makes it. If the table has it already, write [`adopt`](#adopting-an-index) in place of that `add`.

`apply`, `status` and `baseline` look at the database for every external entity: the table, each
declared column, its type, and a default where the member has `@default` or `@generated`. A difference is `ORM436`: `apply`
and `baseline` refuse and name it, and `status` reports it. Nullability and constraints are not compared. A domain is compared
as the type under it. A member with `@postgres::column_type` takes that type alone; another `String` takes `text` and
`character varying` on PostgreSQL. SQLite is compared by the affinity of the declared type. A table that a
pending migration of this project makes, and a later one declares external, is not looked for.

`apply` asks before the first migration runs, so that nothing is applied when something is missing. There is one exception: where a
pending migration **before the one that declares it** has a `sql` block for this database, that SQL may make the table. Then `apply`
asks right before the migration that declares it, and a difference stops the run there: the files before it are applied and
recorded, as with any other error, nothing of that file runs, and the message names it. Correct the declaration, whose file may be
edited while it is not applied. Or write the SQL that lacks in a new file, put the declaration after it with
`goodb migration rebase --move <name>`, and apply again. A script asks the same: in its first migration for what `apply` asks before all, and in each migration for what that one declares. In
one `without transaction` that stops nothing in a tool that goes on after an error, so run it with `psql -v ON_ERROR_STOP=1`.

One that is **declared more than once** is asked for at each declaration, by the same rule. The last one is asked for whole. The database may be
past an earlier one, so that one refuses only what the last would refuse too: that nothing is there, that it is of neither
kind, or that a column of both is as neither says. A column that the last one does not declare is not
looked for, and nothing is when the last one gives another name and the database has what fits under that.

- SQL that drops what is external and makes it again goes in **one** file. In two, a run that stops between them leaves nothing to find, and the
  next `apply` refuses before anything runs, since it is declared already. Then make it by hand, and apply again.
- Only a `sql` block is waited for. A pending `create extension` that makes a table or a view is not: put the extension in the database before, or
  a `sql` block that creates it in a file before the declaration.

## Views

A [view](queries.md#views) is written whole, as the schema has it. `create` writes `create view` for a new one, `alter view` when its
query or its name in the database changed, and `drop view` for one that left. Another layout of the same query is no change.

<!-- example:goml
create module shop;
create entity Order { id: Int @primary; total: Decimal; status: String };
-->
```goml
create view shop.LargeOrder {
  from o in Order
  where o.total >= 1000
  select { o.id; o.total }
}

alter view shop.LargeOrder {
  from o in Order
  where o.total >= 500
  select { o.id; o.total }
}

drop view shop.LargeOrder
```

- A view holds no rows, so `drop view` needs no `--allow-destructive`. A renamed view is a `drop view` and a `create view`.
- A database does not let a table change under a view that reads it. So `apply` and `script` drop the views that are in the way, and
  make them again before the next `sql` block or data statement, or at the end of the file. The file does not name them, and nothing is
  dropped with `CASCADE`. On SQLite every view goes before a table changes.
- On PostgreSQL the owner of such a view, its privileges and its comments, those of its columns included, are given back. A trigger, a rule, a
  default of a column or another option of the view stops the migration instead, and so does a trigger of a view on SQLite: nothing is
  lost without a word.
- At the end of each file every view has to read what there is. When a member that a view reads leaves, alter the view in the same
  file.
- A view needs PostgreSQL 15. `apply` asks the server before the first pending migration and refuses with `ORM690`, with nothing applied. A
  script asks at the start of each migration that makes a view, so those before it stay.
- A view that no migration made is yours, one that is declared `external view` too. When it reads what has to change, the migration stops: drop it in a `sql` block before, and
  make it again after, with its grants on PostgreSQL, which `DROP VIEW` takes with it.

### Materialized Views

A [`@materialized` view](queries.md#views-that-keep-their-rows-materialized) has the annotation and its `rules` in the file too:

<!-- example:goml
create module shop;
create entity Order { id: Int @primary; total: Decimal; status: String };
-->
```goml
create @materialized view shop.StatusTotal {
  from o in Order
  group o by o.status into g
  select { g.status; total = sum(from o in g select o.total) }

  rules {
    primary(status)
    index(total desc)
  }
}

alter @materialized view shop.StatusTotal {
  from o in Order
  group o by o.status into g
  select { g.status; total = sum(from o in g select o.total) }

  rules {
    primary(status)
  }
}
```

- PostgreSQL makes it with its rows and then its indexes. When a table that it reads changes, it is made again, which runs its query
  again. SQLite makes a plain view.
- An `alter view` that changes the `rules` alone makes and drops indexes, and the rows stay.
- One that takes or leaves `@materialized` makes the view again.
- An index that no migration made is lost with the view, so the migration stops when the view has to be made again: write it in `rules`, or drop it in a `sql` block before.
- What comes after it in the same file, as a data statement, a `sql` block or the fill of a column, may write what it reads, so the file ends with a `REFRESH` of
  it. A view that an older migration made is not read again: its rows wait for the next `refresh` of the application.
- The keys hold for the rows that are there when it is made: write what corrects the rows before it.
- A new one over another materialized view shows the rows that the other one keeps, which may be older than what the file wrote.
- `apply` asks PostgreSQL whether a table under it has row level security, and refuses it then (`ORM699`) before the view is made. A script asks
  the same. Both ask again at the end of every file, whatever is in it, with one statement for all the materialized views that the
  schema had at any moment of the file: where row level security came under one, by the file or by hand since, the whole file is
  refused. Drop the view, or remove `@materialized`, in that file. `status` tells of one that got it outside the migrations, also
  where the view differs from what they made.
- A file `without transaction` is asked before its first statement too, and refused there with nothing done, also where it would turn row
  level security off itself: that belongs in a migration before it. A script needs a tool that stops at the first error for that
  (`psql -v ON_ERROR_STOP=1`). Where the file itself
  turns row level security on, the question at its end finds it: what ran stays, and the file is not recorded. Drop the view in a
  migration before it, or turn row level security off again, and apply once more. The file runs from its first statement then, so
  after a refusal at its end each has to bear running twice.
- A `drop view` takes the grants of the view with it. Where a later migration creates the view again, give them again too.
- A view that an earlier file left to something else (`external view`) belongs to whoever has it now, and is not asked about.

### External Views

A migration declares an [external view](custom-types-and-database-features.md#external-views) whole, which runs nothing:

<!-- example:goml
create module sales;
create entity sales.Sale { id: Uuid @primary; shop: Uuid; amount: Decimal };
-->
```goml
external @table("shop_revenue") view sales.ShopRevenue {
  shop: Uuid
  amount: Decimal
}
```

- `create` writes it when the view is new or changed, and when an `external entity` or a `view` of that name becomes one. A view that
  the migrations made stays in the database, and they no longer manage it.
- An `entity` of the project that becomes one has a table with rows, live or kept, so `create` writes a `todo` that asks for its
  `drop entity`. It does the same for one that becomes a `view`: a table and a view cannot have one name.
- `drop view` of an external view forgets it, and runs nothing.
- An external view that **becomes a `view`** is written `adopt view`, with its query, and so is an `external entity` that named a view.
  One that has another `@table` than the view is forgotten with `drop entity`, and the view is made. `@table("revenue")` and none
  are the same name on PostgreSQL alone: give the view the `@table` of the entity where the project runs on SQLite too.
  Of two that refer to each other, one is declared without its references first. `adopt view` makes nothing:

<!-- example:goml
create module sales;
create entity sales.Sale { id: Uuid @primary; shop: Uuid; amount: Decimal };
external @table("shop_revenue") view sales.ShopRevenue { shop: Uuid; amount: Decimal };
-->
```goml
adopt @table("shop_revenue") view sales.ShopRevenue {
  from s in Sale
  where s.amount > 0
  select { s.shop; s.amount }
}
```

  Before the migration runs, `apply` compares what is there. It refuses (`ORM691`) when the view is missing, lacks a column, has no
  `security_invoker` on PostgreSQL, or has another query, and gives both queries. A script does not compare them, and says so.
  On PostgreSQL a query whose tables and subqueries have other aliases, or none, and that is the same in all else is the same query. Any other difference counts:
  `count(*)` is a `bigint`, so it is `count(g) as Long`, and not `count(g)`, which is an `integer`. With other aliases, a view whose
  table got, lost or renamed a column since the view was made is still a difference, so `adopt view` refuses it with `ORM691`.
  SQLite compares the text as it was written.

`apply`, `status` and `baseline` look for every external view: that it is there, that it is a view, and that it has each declared
column with its type. A difference is `ORM436`. SQLite gives a computed column no type, so only its name is looked for.
They are looked for [when an external entity is](#external-entities): before the first migration runs, or right before the one that declares the view where a
pending one before it has a `sql` block.

So a view that only SQL can write, as one over a function that gives many rows, takes three files. The first makes the table:

<!-- example:goml
create module booking;
-->
```goml
create entity booking.Booking { id: Int @primary; room: String; is_pending: Bool }
```

The second makes the function and the view, for each database that the project has:

<!-- example:goml
create module booking;
create entity booking.Booking { id: Int @primary; room: String; is_pending: Bool };
-->
```goml
postgres::sql {
  CREATE FUNCTION booking.pending_all_fn() RETURNS TABLE (id int, room text)
    LANGUAGE sql STABLE
    AS $$ SELECT id, room FROM booking.booking WHERE is_pending $$;
  CREATE VIEW booking.pending_all WITH (security_invoker = true) AS SELECT * FROM booking.pending_all_fn();
}
sqlite::sql {
  CREATE VIEW "pending_all" AS SELECT id, room FROM "booking.booking" WHERE is_pending;
}
```

And the third declares it, which `create` writes once the schema has the `external view`:

<!-- example:goml
create module booking;
create entity booking.Booking { id: Int @primary; room: String; is_pending: Bool };
-->
```goml
external @table("pending_all") view booking.Pending { id: Int; room: String }
```

- `migration create --empty --name pending_view` writes the second file, to be filled by hand. The declaration goes in a file after it: SQL
  in the same file is not waited for.
- A view that a query of GoodbQL can say is better a [`view`](queries.md#views): it is made again when a table that it reads changes.
- PostgreSQL does not see what a function reads, so neither `ORM699` nor the warning of `status` sees row level security under one.
  Write such a function `SECURITY INVOKER`, which is the default, so that the policies hold for who asks, and put no `@materialized` view over it.
- `status` looks at the database as it is, so before the second file ran it says `ORM436`.

On PostgreSQL `status` also **warns** when an external view reads a table with row level security, directly or through other views, and
the view that reads the table has no `security_invoker`, or one on the way is materialized: it then shows rows that the policy hides from who asks. The
message names the view, and what its owner can do.

### A View That Is Not What The Migrations Made

A view of the applied migrations that is not there, is a table or, on PostgreSQL, lacks a column or `security_invoker` is
`Diverged` (`ORM691`), with what corrects it. `baseline` refuses when one is not there, and notes the rest. A view with another query
is a warning of `status` and `baseline`; of the views that were applied
already, `apply` compares the queries on SQLite only, and [one that a migration adopts](#external-views) on both databases.
PostgreSQL is asked to write both queries, from a
temporary view in a transaction that is rolled back; where the role may make none, the warning says that they were not compared.
There, two queries that differ in their aliases alone are the same.

`baseline` records a view with another query all the same, and `status --strict` ends with 1 until the two agree:

- Where the files are right, run what the message says:
  - **PostgreSQL replaces a view** whose columns are the first ones of the other, with the same names and types in the same order. The message
    then has the `CREATE OR REPLACE VIEW` to run, which keeps the owner, the grants, the comments and the views that read it. It sets
    the options of the view anew: `security_invoker` is in the statement, and the message names any other that the view has.
  - **Any other view is dropped and made again**, by the `CREATE VIEW` that `goodb migration script` writes for it. So is a materialized one,
    which has no `OR REPLACE`, with its indexes. On PostgreSQL `DROP VIEW` takes the owner, the **grants** and the comments with it: note them
    before, and give them again. The views that read it go before it and are made after it, and theirs go too.
  - Of a view that lacks a column, the message has both where the types were not compared: in `apply`, and by a role that may make no
    temporary view. Run the first one: PostgreSQL refuses it, and changes nothing, where the columns are others.
- Where the database is right, write its query in the `view` of the schema, and run `goodb migration create`: it writes an `alter view`,
  and `apply` makes the view again from it.

## References By Key And Shared Parts

A migration writes a reference by key and its shared parts as the schema does,
`student: Student by (tenant_id shared, id)` or `room: Room by (tenant_id shared, code)`. A rename of the member of the
owner or of the target takes the foreign key with it, and `keep` and `restore` leave shared columns where they are, since
they belong to their own members. An all-shared reference (owning no column of its own) is added with `add`, altered with
`alter` (e.g. changing `@when_deleted`), and removed with `drop` (since there is no own column to `keep`).

A member that a reference shares does not leave before the reference. Before `keep entity` of the owner, write `drop` of
the reference first; `keep` of the reference has to come before the `drop` of the member. Otherwise it is `ORM351`.

- When the own columns of the reference stay the same (for example adding or removing `tenant_id shared` beside a single
  primary key `id` with `unique(tenant_id, id)`), `alter` replaces the foreign key directly. Starting to share is refused
  (`ORM244`) over rows that point at another tenant.
- When changing the key adds, removes, or replaces own columns of the reference, `create` writes a `declare` block for
  you to complete.

### A Member That Becomes A Relation

A member that holds the code of a room becomes a relation to the room over the same column. `rename` and `alter` of one block
are one change:

<!-- example:goml
create module app;

create entity Room {
  id: Int @primary;
  tenant_id: Int;
  code: String;
  rules { unique(tenant_id, code) }
}

create entity Booking {
  id: Int @primary;
  tenant_id: Int;
  room_code: String;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Booking {
  rename room_code to room
  // Rows that exist may not satisfy this; apply fails then (ORM244).
  alter room: Room by (tenant_id shared, code)
}
```

- The column is `room_code` before and after, so only the foreign key is added. Where the name differs, the column is
  renamed and the data stays: `alter room: Room by (tenant_id shared, code)` alone, over `room: String`, makes `room` the column
  `room_code`.
- The way back is `rename room to room_code` and `alter room_code: String`: the foreign key goes and the column stays.
- A row that refers to nothing stops the migration, and nothing of it stays. On SQLite the table is built again, so `script`
  refuses the change there (`ORM243`): use `apply`.
- An index, a `unique`, a `check`, a primary key of several members and a `by (…)` of another entity that name the member
  go on naming its column, which is `room.code` from then on. Write them so in the schema. A view that reads the
  member is altered in the same file.
- Create the entity that the relation refers to before the `alter`. Where it comes later in the file, what names the member
  names every column of the relation, the shared ones too. So it does inside a `declare`.
- A reference that was kept before the member that it refers by became a relation is restored in a `declare`.
- `create` writes the change where it is sure: the member has the same name, or the same column, and the part has the same
  type and size. Otherwise it writes what it writes for any two members.

The relation has one column of its own, whose type `alter` can give the member; anything else is `ORM236`. So is a member that is
the whole primary key, that another relation shares, or that a policy or an index with a call reads. Leave such members as they are, and add a relation that
shares them: `add room: Room by (tenant_id shared, code shared with room_code)`.

## Collections With A Table Of Their Own

A migration writes [such a collection](references-and-collections.md#collections-with-a-table-of-their-own) as the schema does, with the
`record` of its items written where it stands:

<!-- example:goml
create module app;

create entity Customer {
  id: Long @primary;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Customer {
  add addresses: List<record { street: String; zip: String? }>(table: "customer_addresses")
}
```

- `create` writes `add` for a new one and `alter` for one whose options or `record` changed; the rows stay. A column that
  `owner`, `key`, `index` or `value` names anew is renamed, and so is one that is named after a renamed owner.
- **What destroys rows is left to you.** For a collection or a member of a `record` that left the schema, `create` writes a
  `todo` with what to write. `drop titles` drops the table, and `apply` runs it only with `--allow-destructive`. There is no
  `keep` for a collection. One whose table an entity takes over [keeps its rows](#a-collection-that-becomes-an-entity).
- A change that the rows cannot follow (another kind, a narrower type, values to `record`, a required member of a `record`)
  is a `todo` too: write it with `declare`, or move the rows with `sql`.
- **A renamed member of a `record`** is one that leaves and one that is new. Keep its column with `@column`: when nothing
  else changed, `create` leaves a `todo` with the `declare` that keeps the values. A `@check` that names the member counts
  as a change, and the `todo` then says what the `declare` has to be about. To rename the column too, the `run` of the
  `declare` renames it and, on PostgreSQL, each constraint that is named after it (`ALTER TABLE … RENAME CONSTRAINT`).
- Turning a column into a table, or back, moves data: `create` writes nothing (`ORM418`). Write a migration with
  `create --empty`: add the member under another name, copy the values with `sql`, drop the old one and rename the new one.
- `keep entity` of the owner leaves its tables where they are, and `drop entity` drops them with it.

### A Collection That Becomes An Entity

An item has no policy of its own: it is reached where the row of its owner is. When the items need one, or a reference, the
collection becomes an entity **over the same table**, and the rows stay where they are. Before:

```goql
module app

session tenant_id: Uuid

record Address { street: String; zip: String? }

entity Customer {
  tenant_id: Uuid @default(session.tenant_id)
  id: Int
  addresses: List<Address>(table: "customer_addresses")

  rules {
    primary(tenant_id, id)
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

After, where a role of its own reads the addresses of every tenant:

```goql
module app

session tenant_id: Uuid

entity Customer {
  tenant_id: Uuid @default(session.tenant_id)
  id: Int
  addresses: Set<Address>

  rules {
    primary(tenant_id, id)
    postgres::policy(tenant_id == session.tenant_id)
  }
}

@table("customer_addresses")
entity Address {
  tenant_id: Uuid @column("customer_tenant_id") @default(session.tenant_id)
  customer: Customer by (tenant_id shared, id) @when_deleted(delete)
  position: Int
  street: String
  zip: String?

  rules {
    primary(tenant_id, customer, position)
    postgres::policy(tenant_id == session.tenant_id)
    postgres::policy(true, to: "courier", for: "select")
  }
}
```

`create` leaves a `todo` for each side, as it cannot know that the rows are the same. Write one `declare` in place of the two,
which runs nothing, and after it what the database does not have yet:

<!-- example:goml
create module app;

create session tenant_id: Uuid;

create entity Customer {
  tenant_id: Uuid @default(session.tenant_id);
  id: Int;
  addresses: List<record { street: String; zip: String? }>(table: "customer_addresses");

  rules {
    primary(tenant_id, id);
    postgres::policy(tenant_id == session.tenant_id);
  }
}
-->
```goml
module app

declare {
  alter entity Customer { drop addresses }

  create @table("customer_addresses") entity Address {
    tenant_id: Uuid @column("customer_tenant_id")
    customer: Customer by (tenant_id shared, id) @when_deleted(delete)
    position: Int
    street: String
    zip: String?

    rules {
      primary(tenant_id, customer, position)
    }
  }
} run {}

postgres::sql { DROP POLICY customer_addresses_policy ON app.customer_addresses; }

alter entity Address {
  alter tenant_id: Uuid @column("customer_tenant_id") @default(session.tenant_id)
  add postgres::policy(tenant_id == session.tenant_id)
  add postgres::policy(true, to: "courier", for: "select")
}
```

- **The entity in the `declare` says what the table has**: the columns of the key of the owner (`<owner>_id`, or
  `<owner>_<part>` for each part, unless `owner:` names it), `position`, `key` or `value` and the members of the `record`, each
  under its column; the primary key of the owner and then the position, key or value; and `@when_deleted(delete)`, since the items go with
  their owner. Goodb does not compare it with the table when it applies: run `status` after it, which names a constraint that differs.
- **Policies and session defaults are not for a `declare`** (`ORM243`). They go in the `alter entity` after it.
- **The table of a collection has the policy of its owner**, where the owner has one. Drop it in a `postgres::sql`, before
  the `alter` makes the one of the entity, which has the same name. An owner without a policy has none: leave that line out.
- **The entity needs a policy of its own for every role**, as the first one above. If it is to have none, write
  `ALTER TABLE app.customer_addresses DISABLE ROW LEVEL SECURITY;` beside the `DROP POLICY`. Row level security stays on after
  the policy is gone, and then every role but the owner of the table reads no rows, with no error. `status` and `baseline` warn of such
  a table, and `apply` once it ran. Without row level security every role with a grant reads all of its rows.
- `apply` asks for `--allow-destructive`, since the file says `drop addresses`. Nothing is dropped: the `run` is empty. Read what
  else is pending before you give it.
- It is one migration, in one transaction, so no other connection sees the table without a policy. SQLite runs the same file,
  without the policies.
- A shape that read `addresses` in the order of its positions now reads a `Set`: write `order by` where the order matters.

**Where the tenant is a reference**, as `shop: Shop` in place of `tenant_id: Uuid`, the entity has a foreign key that the table
does not: the table of a collection refers to its owner alone. The member is `shop: Shop @column("order_shop_id")`, and the `run` of the `declare`
makes the key:

<!-- example:goml
create module app;

create entity Shop { id: Int @primary };

create entity Order {
  shop: Shop;
  id: Int;
  lines: List<String>(table: "order_line");

  rules { primary(shop, id) }
}
-->
```goml
module app

declare {
  alter entity Order { drop lines }

  create @table("order_line") entity Line {
    shop: Shop @column("order_shop_id")
    order: Order by (shop shared, id) @when_deleted(delete)
    position: Int
    value: String

    rules { primary(shop, order, position) }
  }
} run {
  postgres::sql {
    ALTER TABLE app.order_line ADD CONSTRAINT order_line_order_shop_id_fkey
      FOREIGN KEY (order_shop_id) REFERENCES app.shop (id);
  }

  sqlite::sql {
    CREATE TABLE "order_line_new" (
      "order_shop_id" INTEGER NOT NULL,
      "order_id" INTEGER NOT NULL,
      "position" INTEGER NOT NULL,
      "value" TEXT NOT NULL,
      PRIMARY KEY ("order_shop_id", "order_id", "position"),
      FOREIGN KEY ("order_shop_id") REFERENCES "app.shop" ("id"),
      FOREIGN KEY ("order_shop_id", "order_id") REFERENCES "app.order" ("shop_id", "id") ON DELETE CASCADE
    );
    INSERT INTO "order_line_new" SELECT "order_shop_id", "order_id", "position", "value" FROM "order_line";
    DROP TABLE "order_line";
    ALTER TABLE "order_line_new" RENAME TO "order_line";
  }
}
```

- The `todo` that `create` leaves names the foreign keys that the table lacks, with the SQL of PostgreSQL. With an empty `run`, `apply` warns
  of each and `status` is `Diverged` (`ORM645`).
- SQLite adds no foreign key to a table, so there the table is written again. Leave out the block of a database that the project does not have. Where
  it has both, both are needed: a `declare` with nothing to run on one of them is refused there.

## SQL Blocks

A migration holds SQL where `create` cannot write a change, or where only the database can say it:

```goml
sql { DELETE FROM app.audit WHERE id < 0; }
postgres::sql { CREATE INDEX audit_at ON app.audit (at); }
sqlite::sql { CREATE INDEX "audit_at" ON "app.audit" (at); }
```

`sql { … }` runs on every database, `postgres::sql { … }` on PostgreSQL alone and `sqlite::sql { … }` on SQLite alone:
`database::thing` exists in that database only, and is written with `::`. There is no form for a list of
databases: write one block for each. Neither `postgres` nor `sqlite` is a reserved word.

Earlier versions wrote `sql(postgres) { … }` and `sql(sqlite) { … }`. Each is now `ORM105` with the new text, and the
converter rewrites them, leaving every body byte by byte:

```bash
dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
```

The hash of a migration is that of its text, so run `goodb migration lock` after it.

## Checks Written In SQL

A [check written in SQL](types-and-constraints.md#checks-written-in-sql) is in a migration as it is in the schema. A change of its
text, database or name is a `remove` and an `add`. `remove postgres::check(name: "x")` removes that of PostgreSQL, and
`remove check(name: "x")` every check of that name. SQL that the database refuses stops the migration that adds it.

Renaming a column does not change the text of a check. The database rewrites the constraint that it has, while the schema
and the migrations keep the old name. `create` says so in a comment where it writes or suggests a rename. Change the SQL
in the same migration:

<!-- example:goml
create module app;

create entity Item {
  id: Long @primary;
  code: String;

  rules {
    check("length(code) = 3", language: "sql", name: "code_length");
  }
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Item {
  rename code to sku
  remove check(name: "code_length")
  add check("length(sku) = 3", language: "sql", name: "code_length")
}
```

The same holds for a column that is dropped: remove the check that names it in that migration.
A change of the type of a column that the SQL names writes the check again with the text that the migrations hold, so
update the SQL before that change, or with it.

PostgreSQL goes on without that change. SQLite does too until a migration has to build the table again, which it then
refuses: the table holds a constraint that no migration declares. A migration that only changes the SQL, before that one,
lets it run. A new database, or a check that is added again later, gets the old text and fails on it.

**A check that goes from SQL to the language**, with the same rule and the same name, needs nothing of the database. `create` writes
the `remove` and the `add`, which make the constraint again and read every row. Put the two in a `declare` with an empty
`run`, and the migrations know the new form while nothing runs:

<!-- example:goml
create module app;

create entity Booking {
  id: Long @primary;
  starts_on: Date;
  ends_on: Date;

  rules {
    check("starts_on <= ends_on", language: "sql", name: "booking_dates");
  }
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
declare {
  alter entity Booking {
    remove check(name: "booking_dates")
    add check(starts_on <= ends_on, name: "booking_dates")
  }
} run {}
```

- Goodb does not compare the two rules: that they are the same is yours to know. Where they differ, leave what `create` wrote.
- SQLite compares the text of the constraint when a later migration builds the table again. Case, spaces and quotes around names do not
  count, but `ends_on >= starts_on` is another text than `starts_on <= ends_on`, and that migration is then refused. Keep what
  `create` wrote for such a check.
- A check that a [`sql` block](#sql-blocks) made is in no migration, so it has no `remove`: the `declare` only adds it.

## Data Statements

A migration writes rows with the `insert`, `update` and `delete` of a
[mutation](mutations.md), with literals and `now()`; `set` takes `+=`, `-=` and
[`??=`](mutations.md#assigning-only-what-is-missing):

<!-- example:goml
create module app;

create entity Plan {
  id: Int @primary;
  name: String;
}

create entity Customer {
  id: Int @primary;
  plan: Int?;
}

create entity Coupon {
  id: Int @primary;
  code: String;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
insert Plan p { p.id = 1; p.name = "free" }
update Customer c where c.plan is null set { c.plan = 1 }
delete Coupon c where c.code == "expired"
```

A statement is read against the schema **as it is at its line**, so it stays right when a later migration renames or
drops what it names; a name that an earlier line dropped is `ORM239`. It takes no parameters, `with`, `returning`,
`when` or call of a function of the database, and `insert` writes one row. To write a to-one reference with a literal,
assign its own key part(s) (`t.boss.id = 1`, or `t.boss = null` for an optional reference); to compare one with a
literal, name the key part (`t.boss.id == 1`).

An `insert` that leaves out a member whose `@default` calls a function calls it, as that of a mutation does: the function
as the migrations declare it at that line. A function without a name for a database, such as one of `postgres::` alone
on SQLite, leaves the migration without SQL there: `apply` runs no pending migration and `script` writes nothing, so
assign the member. A migration has no session: a `session.x` written in a statement is `ORM239`, and a member whose
`@default` is `session.x` has to be assigned.

`apply` runs the statements in the transaction of their migration, in the order written, and says how many rows each
affected (not those of a cascade or a trigger). A migration `without transaction` holds none. When the database refuses
one (`ORM251`), nothing of the migration is kept. SQLite checks the references of the rows before the commit, where
PostgreSQL checks them at each statement, but for a reference with
[`@checked_at(commit)`](references-and-collections.md#foreign-keys). `script` writes the same statements with their
values in them; for SQLite, one that changes a collection needs the functions of the Goodb provider, which the `sqlite3`
shell does not have.

PostgreSQL alters no table that still has rows to check. So in a schema with `@checked_at(commit)`, any change of the
schema that comes after a data statement or a `sql` block, a new entity too, has the rows checked first
(`SET CONSTRAINTS ALL IMMEDIATE`): write rows that need each other with no such change between them. A data statement
over a table with a [forced policy](multi-tenancy.md) has them checked too, its own rows and those that wait. Goodb does
not know what a `sql` block does: begin one that alters a table after rows were written with
`SET CONSTRAINTS ALL IMMEDIATE;`, or PostgreSQL refuses it (`pending trigger events`). The rows that data statements
write after the block wait for the commit again.

## Applying

`apply` takes a lock of the database for its whole run, so that processes that start together take turns, and runs each
migration in a transaction. On SQLite the lock is a file beside the database, `<database>.goodb-lock`, which stays there
after the run: keep it out of version control. `apply` stops at the first one that fails. It prints what it applied, and then the failure: the file,
the line, the SQL, what the database said, and what was applied before (`ORM244` when rows refuse, with the query that finds
them; `ORM251` otherwise).

A migration with `drop` is refused without `--allow-destructive` (`ORM245`). The history is `"goodb"."migration_history"` on
PostgreSQL and `goodb_migration_history` on SQLite. It is recorded by name, so a migration that was renumbered by a rebase is
not run again.

SQLite changes a table in place where `ALTER TABLE` can, and rebuilds it otherwise, keeping the rows. It refuses a rebuild
that would lose a column, a view or a trigger that the files do not know (`ORM249`).

## Extensions

`create` writes the [extensions](custom-types-and-database-features.md#extensions-of-postgresql) of the schema before the modules and tables, in
the order of their declarations:

```goml
create postgres::extension unaccent @schema("public")
```

| Statement | Does |
| --- | --- |
| `create postgres::extension x @schema("s")` | Activates it, creating the schema when it is missing |
| `alter postgres::extension x @schema("s")` | Moves it (`ALTER EXTENSION … SET SCHEMA`) |
| `keep postgres::extension x` | Records that it left the schema; the database keeps it |
| `restore postgres::extension x` | Takes a kept one back |
| `drop postgres::extension x` | Removes it; `apply` needs `--allow-destructive` |

An extension that leaves the schema is not dropped: `create` writes `keep`, with the `drop` as a comment beside it, and
`status` lists it as kept. SQLite passes over all of them.

Before it runs the first pending migration, `apply` looks at every extension that they name:

| Found | Then |
| --- | --- |
| Not active, may be created | Creates it in the transaction of its migration |
| Active in the schema declared | Nothing to do, also for a role without the right to create extensions |
| Active in another schema | Refuses (`ORM252`): write `@schema`, or move it with `ALTER EXTENSION … SET SCHEMA` |
| No right to create it | Refuses (`ORM253`) before anything is changed, with the command for an administrator |
| Not on the server, or it requires one that is not active | Refuses (`ORM254`): install it on the server, or declare what it requires |

The owner of a trusted extension cannot move it: that is `ORM253` too. A server with rules of its own may refuse what the
catalogue allows; `apply` then says the error of the database with the same code, and the migration is rolled back. A
`script` carries the same guards, and stops at an extension that is active elsewhere.

## Indexes

A migration says an [index](types-and-constraints.md#indexes) in the words of the schema:

<!-- example:goml
create module app;
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
create entity Ticket {
  id: Long @primary
  status: String
  tenant_id: Long
  created_at: DateTime

  rules {
    index(status, where: status == "open", name: "ix_ticket_open")
  }
}
```

<!-- example:goml
create module app;

create entity Ticket {
  id: Long @primary;
  status: String;
  tenant_id: Long;
  created_at: DateTime;

  rules {
    index(status, where: status == "open", name: "ix_ticket_open");
  }
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Ticket {
  add index(tenant_id, created_at desc)
  remove index(name: "ix_ticket_open")
}
```

- `create entity … { … rules { index(…) } }` and `add index(…)` bring an index, and `remove index(name: "…")` takes away the index of that name, which is the
  one PostgreSQL has, written or derived; a partial unique index too. A member restated by `alter` or `restore` says no
  index.
- `migration create` writes what differs. A changed index is removed and added.
- A dropped index loses no data, so it takes no `drop` and no `--allow-destructive`.
- A partial unique index that is added over rows that repeat makes `apply` fail (`ORM244`), and `create` warns of it.
- A renamed member or entity keeps its indexes, and a derived name follows. A member that is dropped or kept takes with it
  the indexes that name it, in their members or in their condition.
- An index over a part of a reference (`index(room.id, day)`) follows a rename of the reference and of the part. Where the
  part leaves the key of the reference, `create` writes the `remove index(name: "…")` of it. The same holds of a part in the
  `where:` of an index and in a `check`.
- A rebuild of a SQLite table makes its indexes again. It is refused (`ORM249`) while the SQL condition of an index names
  a column that was renamed or dropped, as for a [check in SQL](#checks-written-in-sql): remove the index, or add it with
  the new SQL.
- `status` answers `Diverged` (`ORM574`), and exits with 1, for an index of the applied migrations that the database lacks
  or has as another one. `apply`, once it ran, and `baseline`, for what it records, warn of the same; `mark` looks at
  nothing. See [what is compared](#what-is-compared-of-an-index).
- `CREATE INDEX CONCURRENTLY` is not offered, as a migration runs in a transaction: building an index locks the writes of
  its table for as long as it takes.

### Indexes Over Computed Members

An index over a [computed member](types-and-constraints.md#an-index-over-a-computed-member) is in a migration as the expression that
the member had, in parentheses, and not as its name, since a file is replayed after the body changed. Its `name:` is always written:

<!-- example:goml
create module app;

create entity Sale {
  id: Int @primary;
  total: Decimal;
  discount: Decimal?;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Sale {
  add index((total - (discount ?? 0)) desc, id, name: "sale_net_id_idx")
}
```

- **When the body changes, `create` writes the removal and the new index** of each index that reads it, directly or through another
  member, in any module. A change that leaves the SQL as it was, as a parenthesis that means nothing or a `let`, writes nothing.
- A `unique` that is made again makes `apply` fail where the rows repeat (`ORM244`), as any other.
- The expression reads the columns of the table, literals and the functions that the migrations declare. It follows a rename of a
  member, and a member that is dropped takes the index with it.
- `status` and `adopt` compare the expression as they do [a call in the key](#what-is-compared-of-an-index).

### Computed Members That The Table Keeps

A computed member with [`@stored`](types-and-constraints.md#a-computed-member-that-the-table-keeps) is in a migration as a member,
with its type and with the expression that it had, which reads the members of the row by their names:

<!-- example:goml
create module app;

create entity Payment {
  id: Int @primary;
  created_at: DateTime;
  paid_at: DateTime?;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Payment {
  // The database computes it for each row: the table is written again, and is locked meanwhile.
  add moment: DateTime @stored(paid_at ?? created_at)
}
```

- **`add` and another body write the whole table again**, and nobody reads or writes it meanwhile. `create` says so above
  the statement. For a large table, choose the hour.
- When the body changes, `create` writes `alter moment: DateTime @stored(…)`. No database changes what a column is computed from, so
  the column and the indexes over it are made again. Nothing is lost: the values come from the row.
- `@stored` put on a member is an `add`, and taken off a `drop`, which is not destructive. An index over the member is removed and added
  with it, since it is over an expression without `@stored` and over a column with it.
- It follows the rename of a member that it reads. `drop` and `keep` of such a member are refused while the column reads it: `create`
  writes first what the column becomes. A change of the type of such a member makes the column again around it.
- It takes no `= value`, and the rows that exist have theirs at once. SQLite adds no such column to a table that exists, so the table is
  made again there, which a script cannot do.
- A member with values that somebody wrote becomes a computed one only by your hand: `create` writes a `todo` with the `drop`, which is
  destructive, and the `add`.
- `status` and `baseline` ask the database what it computes, and compare it as they do the expression of
  [an index](#what-is-compared-of-an-index). A column of another expression is `ORM665`, with the column as it has to be.

`adopt moment: DateTime @stored(…)` in `alter entity` takes a column that the database computes already: `apply` compares its type and
its expression before anything runs, and then only records it. A column that is not kept (`VIRTUAL`), that somebody writes, or that is
computed in another way is `ORM575`. What is said of [adopting an index](#adopting-an-index) holds: the migrations before it leave
the column as it is, and the file is locked again after the edit.

### Adopting An Index

`create` looks at no database, so for an index that the database already has it writes `add index(…)` (or `rules { index(…) }` in `create entity`),
which fails with `42P07`, or `already exists` on SQLite. Change the word:

<!-- example:goml
create module app;

create entity Ticket {
  id: Long @primary;
  tenant_id: Long;
  created_at: DateTime;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Ticket {
  adopt index(tenant_id, created_at desc)
}
```

`adopt` takes what `add` takes: `index`, `postgres::index` and `unique(…, where: …)`. `apply` looks for the index by its
name before anything of that migration runs, and [compares it](#what-is-compared-of-an-index); it runs no SQL and records.
One that is missing or is another, its condition included, is `ORM575`, which says what differs. For the replay it is `add`.
When the condition means the same and is written in a way that is not taken for the same, make the index again as the
migration says it, or say it in the schema and in the `adopt` as SQL (`where: "…", language: "sql"`).
The file is not the one that `create` hashed any more: run `goodb migration lock`, or `status --strict` fails for the stale
hash (`ORM235`).

The database is compared as the migrations before it left it, so the migration of an `adopt` leaves what the index is
over as it was: one that makes, drops, renames or moves its table, renames, drops or makes again a column of its key, `include:` or condition, or
removes an index of that name from the table is refused. Rename in a migration after it. An index that the database has
under another name is not found: write its `name:`. For a `create entity`, the table is new and has no index to
adopt. `script` neither writes nor checks anything for an `adopt`, and says that the condition of an adopted index,
and the calls and collations of its key, are not compared. `adopt` is
not part of `declare`.

### What Is Compared Of An Index

The index is looked for by its name, and what the catalog of the database says of it is compared: its table, its columns in
order with their direction and the place of NULL, whether it is unique, its access method and `include:` (PostgreSQL),
`NULLS NOT DISTINCT` (which [`distinct_nulls: false`](types-and-constraints.md#nulls-that-are-the-same) says), whether it is valid, and whether it has a condition.
The index of a `DEFERRABLE` constraint is another one, whatever its `INITIALLY` says: `on conflict` does not take it, and
it can hold two equal rows until the commit.

When a partial index matches structurally, its `where` condition is compared too, by `status`, by `baseline` and, for an
adopted index, by `apply`. On PostgreSQL, Goodb compares `pg_get_expr` of the existing index against that of the declared
one built over a temporary copy of the table inside a rolled-back transaction, leaving nothing in the database. So what
PostgreSQL writes in one way is one condition, such as `IN` and `= ANY`, or the casts that it adds. On SQLite, it
compares the tokens of `WHERE` from `sqlite_schema`, ignoring whitespace, comments, quoting, keyword/identifier case, the
outer parentheses and `!=` for `<>`. Nothing more is taken for the same: conditions that only mean the same, such as the
two sides of an `AND` exchanged, or `==` for `=` on SQLite, differ. So does, on SQLite, a parenthesis more or less inside the condition.

What a difference does depends on who asks:

- `apply`, for an [adopted index](#adopting-an-index), refuses the migration (`ORM575`) before anything of it runs, with
  the condition of the database and that of the migration.
- `status` and `baseline` **warn**, with both conditions (`status` leaves `State: UpToDate` and exit code `0` without
  `--strict`).

A condition that cannot be compared, as when the PostgreSQL role cannot create a temporary table, or another session keeps
the table locked for more than a second, is a warning with the reason, and never a refusal. Operator classes are not compared.

A [call in the key](types-and-constraints.md#an-index-over-a-function) is compared too. PostgreSQL writes the call of the
declared index and that of the one it has over the same temporary copy of the table; on SQLite the tokens are compared. A
call that differs makes it another index, and not a warning. Where the two cannot be compared, as when the role cannot
create a temporary table, `status` and `baseline` warn with the reason, and `adopt` refuses (`ORM575`).

So does a **collation**: an index that orders a column by another collation than that of the column, as `(name COLLATE "C")`,
or a call by another than it has by itself, as `lower(name COLLATE pg_c_utf8)`, is another index. The message names the
collation. GoodbQL has no form for it, so such an index stays in a [`sql` block](#sql-blocks), under a name that no
declared index has.

On PostgreSQL, `adopt unique(shop, code, distinct_nulls: false, name: "…")` takes the index of a constraint `UNIQUE NULLS NOT DISTINCT`
too, and `remove index(name: "…")` removes that constraint. On SQLite the key has to be the one that Goodb makes:
`(shop, ifnull(code, ''), code IS NULL)`.

The message names the table, the index, what differs, and the statement that makes the index of the migrations.

### Periods That Do Not Overlap

[`postgres::no_overlap`](types-and-constraints.md#periods-that-do-not-overlap) is added, adopted and removed as an index is,
and is a constraint of PostgreSQL:

<!-- example:property GoodbDatabases=PostgreSql -->
<!-- example:goml
create module app;

create postgres::extension btree_gist;

create entity Booking {
  id: Long @primary;
  room: Int;
  starts: DateTime;
  ends: DateTime;
}
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
alter entity Booking {
  add check(starts < ends)
  add postgres::no_overlap(starts, ends, per: room)
}
```

- **Write the `add check` before the `add postgres::no_overlap`**, as `create` does. In the other order, a row that ends before it
  starts fails with `22000` of PostgreSQL, which names neither the table nor the check.
- `remove postgres::no_overlap(name: "…")` takes it away. The check is added and removed by itself, and at the end of a file a
  rule has its check, as in a schema.
- **Rows that overlap already** make `apply` fail (`ORM244`), with the query that lists the pairs, and nothing is left behind.
  `create` warns of it. PostgreSQL takes no `NOT VALID` here.
- **`add` locks the table for reads and writes** while it makes the index and checks each row. That time grows with the rows of
  the table: try it on a copy of a large table first. **400 000 rows took about 12 seconds** on PostgreSQL 17, and about 10 on 18, where a
  `unique` over two columns of the same table took a quarter of one. It was a server with a processor of 2.7 GHz and the table in
  memory, with 1000 rooms of 400 bookings each and a `Uuid` in `per:`.
- PostgreSQL has no `CONCURRENTLY` for it, and 1 GB of `maintenance_work_mem` in place of 64 MB gave the same time. What shortens it is a `where:`
  that leaves rows out: of the same table, a rule over the last 40 000 rows took 1.1 seconds. It then holds for those rows alone, so leave out
  only what nobody writes any more, as bookings that are long over.
- A renamed member, reference or entity keeps the rule, and a derived name follows. Before a member of it is dropped or kept,
  `create` writes the `remove`.
- Another type of the start and the end takes a `declare`, as any type does, and `create` writes the `remove` of the rule
  before it and the `add` after.
- `status` says `ORM645`, and `apply` and `baseline` warn, of a rule that the database lacks or has as another one, with the SQL
  that makes it. Its parts are compared in any order, with its `where:` and that it is not `DEFERRABLE`; the bounds `'[)'`
  written out are the same rule, and `'[]'` is that of `includes_end: true`. What could not be compared is a warning.
- `adopt postgres::no_overlap(…, name: "…")` takes one that a `sql` block made, and refuses another one with both
  definitions (`ORM575`): with other bounds, another `where:`, `DEFERRABLE`, or over a generated column of a range, which stays
  in its `sql` block. One over `daterange(first_day, last_day, '[]')` is adopted
  [with `includes_end: true`](types-and-constraints.md#a-period-that-has-its-last-day); one over
  `daterange(first_day, last_day + 1)` is another text, and stays in its block. The rule with the option and without it are two: `create`
  writes a `remove` and an `add`. It is of the rule alone: where the database has no such check, `create` writes the `add check(…)` of
  the schema beside it.

## Session Values And Policies

`create` writes the [session values and policies](multi-tenancy.md) of the schema: a session value before what reads it, and
a policy in the `rules` block of the entity it holds.

<!-- example:goml
create module app;
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
create session tenant_id: Uuid

create entity Note {
  id: Uuid @primary
  tenant_id: Uuid @default(session.tenant_id)

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

| Statement | Does |
| --- | --- |
| `create session x: T @setting("a.b")` | Declares the value; without `@setting`, the setting takes the name of the module and of the value |
| `alter session x: T @setting("a.b")` | States the value again, whole; what reads it is written again |
| `drop session x` | Removes it, once nothing reads it, in any module |
| `alter entity E { add postgres::policy(…) }` | Joins the condition to the policy of the table with `AND` |
| `alter entity E { remove postgres::policy(…) }` | Removes the condition, written as it was declared; `apply` needs `--allow-destructive` |

An entity of another module reads the value as `module.session.x`, in a policy and in a `@default`. `rename module` changes
that name with the module, and `keep module` and `drop module` are refused while an entity of another module reads one of its values.
After `keep module`, an entity that reads one is not created or restored before `restore module`.
An entity that `rename entity a.E to b.E` moves reads the value of `b` where `b` declares the name by then, and goes on with that of `a`
where it does not.

`create` writes by itself only what narrows — including gaining `force: true` on an existing policy (`remove` + `add`). A
policy that leaves the schema, changes, or loses `force: true` is a comment in the file for you to decide, and applying
its removal requires `--allow-destructive`. Neither gaining nor losing `force: true` drops or recreates the policy:
PostgreSQL receives only `ALTER TABLE … FORCE ROW LEVEL SECURITY` or `NO FORCE ROW LEVEL SECURITY`. `status`, `apply`
and `baseline` also check `relforcerowsecurity` where the schema declares `force: true`, reporting its lack as `ORM554`
(and leaving an undeclared `FORCE` untouched with a warning, which `status --strict` ends with 1 for: declare
`force: true` where the table keeps it).

Any PostgreSQL migration that contains a `.goml` data statement, a column fill (`alter c: T = value` or
`alter c: T? = value`), a column added with `@default(f())`, a check written in SQL (`language: "sql"`), or an `sql`
block runs with `SET LOCAL row_security = off` (or `SET row_security = off` for `without transaction` migrations, reset
afterwards) in both `apply` and `script`, whether or not `force: true` is declared in the schema. A migration of pure
DDL alone keeps its text, and a table owner without `FORCE` sees no difference.
With `row_security = off`, PostgreSQL fails loudly (`42501`) instead of silently touching zero rows: for a raw `sql`
block touching a forced table, for a data statement or fill hitting a table whose `FORCE` was set outside the schema
(or that became `external`), for a migrating role that is neither the table owner nor `BYPASSRLS` (nor superuser) over
**any** policed table — with or without `force: true` — and for an existing `sql` block that switches to such a role
with `SET ROLE` and reads or writes a policed table. DDL such as `CREATE INDEX CONCURRENTLY` still succeeds. The way
out when `42501` stops a migration is to run migrations as the table owner or as a role with `BYPASSRLS`. Inside a
`postgres::sql` block, `SET [LOCAL] row_security = on` lasts until the end of that block — letting the block run its
own statements under a policy that admits the role — and Goodb restores `row_security = off` at the end of the block,
before the next change, in both `apply` and `script` (with or without a transaction). Goodb's own column fills, foreign key
additions, and `.goml` data statements (`update`, `insert`, `delete`) over a declared forced table conditionally lift
and restore `FORCE ROW LEVEL SECURITY` inside the migration's transaction (in both `apply` and `script`) only when
`pg_class.relforcerowsecurity` is true and the current role does not have `SUPERUSER` or `BYPASSRLS`, so every row is
reached, a failure rolls back with the table still forced, a table without `FORCE` stays without it, and a non-owner
migrating with `BYPASSRLS` and grants does not fail with "must be owner". SQLite passes over `postgres::policy` (with
or without `force: true`), and refuses the migration that brings a `policy`.

## Functions That Defaults, Indexes And Views Call

A [default that a function gives](schema-basics.md#a-default-that-a-function-gives) is in a migration with the
declaration of its function, which `create` writes before what calls it, and so is an
[index over a function](types-and-constraints.md#an-index-over-a-function), and a `view` whose query calls one:

<!-- example:goml
create module app;
-->
<!-- example:wrap
module app;

/* block */
-->
```goml
create function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7"

create entity Product { id: Uuid @primary @default(uuidv7()) }
```

| Statement | Does |
| --- | --- |
| `create function f(…): T = "name"` | Declares it, written as in a schema. It runs nothing in the database |
| `alter function f(…): T = "name"` | States it again, whole; the columns that call it are set again, and an index or a view that calls it is made again |
| `drop function f` | Removes it, once no default, no index and no view calls it |

A default of a migration names the module of its function when it is not that of the entity, since a migration has no
traits: `@default(platform.uuidv7())`. `create function` comes before what calls it, `alter function` and
`drop function` are held to the callers of every module, and `rename module` changes the calls with the module.
A view is held to what it calls at the end of the migration, so `alter function` and `alter view` may stand in one file.
As with the entities that it reads, a view that names the function of a renamed module is altered in the same migration.

`create` writes a function with the first default, index or view that calls it, and leaves `drop function` for you, as a comment. One
that moved to another module of the schema, the same function in the database, is the exception: `create` writes
`drop function` for the former declaration once no default, no index and no view calls it.
[`@pure`](custom-types-and-database-features.md#a-pure-function) is part of the declaration, as in `create @pure function tax(amount: Int): Int = "tax"`, and `alter` states it
too. Where a file has the function, `create` writes an `alter` when it comes or goes. It runs nothing for an index, and a view
whose SQL it changes is made again.
The migration that takes the last member off it,
leaving only what is kept to call it, asks with `todo`; where only what is kept called it already, `create` writes
nothing until nothing does. A new
signature of a function that a default calls is a comment too: order it with the change of the default.
One that views alone call is written, with the views that change.

`select distinct (…)` in a view is the call of a `function distinct` where the module has one at that statement, as in the
build, and distinct values elsewhere. So a schema that begins to declare it gets an `alter view`, though the text of the
view is the same. A file where the function cannot be called so, as it takes another type, has distinct values there, as
it had before views could call functions. Only a view above what it names in the same file is always the call: where the
function does not take its value, the file is refused, and the view goes below.

For a schema that declares the function no more while the migrations still have it, `create` writes no file and says so of
the view (`ORM688`), and `status` says it in place of the drift. Name the value, as
`let value = (s.amount + 1) * 2 select distinct value`, and run `create` again. Where the parentheses hold the whole value
and it begins with a name, `select distinct s.amount` without them is the same; elsewhere it would be another value. A
view that the migrations made gets an `alter view`, which keeps its owner, privileges and comments, and
`drop function distinct` can follow. To keep the schema as it is, write a file by hand (`create --empty`) with `drop view`,
`drop function distinct` and `create view`, in this order, and give the privileges of the view again.

The same holds for a name of [the language](queries.md#the-functions-of-the-language): `lower(s.name)` in a view is the call
of a `function lower` where the module has one, and that of the language elsewhere. Where the schema gives its own
`function lower` up, write `std.lower(s.name)` in the view, and run `create` again. An index, a `unique` and a `@default` stay
as they are in the schema: `create` writes `std.lower(name)` and `std.now()` in the migration while the function is there.

The function itself has to be in the database before the column: put the `sql` block that creates it above the statement
that uses it, in the same file or an earlier one. A required member with such a default is added to a table with rows
without a `todo`, and the function is called for each row. On SQLite the table is rebuilt for this, and `apply` has no
function of your application: a function that is not one of SQLite stops the migration, with nothing changed, when the
table has rows. Add the member as optional, fill it from your program, and require it in a later migration.

## Functions That Are Missing

On PostgreSQL, `status` says which [functions that the schema declares](custom-types-and-database-features.md#functions-of-the-database) the
database does not have, by name and types of the parameters, and `status --check` fails for them. It asks the database to
resolve each call, without running it, so it needs the project and a connection. `apply`
builds no project of its own accord; with `--project` it ends by saying the same as a warning.

## Scripts For Another Tool

```bash
goodb migration script --provider postgres --from 3 > deploy.sql
psql -v ON_ERROR_STOP=1 -f deploy.sql
```

Each migration is one block that records itself and refuses to run twice, or without the one before it. A SQLite script is for
`sqlite3 -bail`. A script cannot look into a database, so it refuses a SQLite table rebuild (`ORM243`): apply that one with
`apply`, or run your own SQL and record it with `mark --applied`.

## Two Branches

Two branches that each add a migration conflict in `migrations.lock`. Keep both lines while you resolve it, or take those of
the other branch, and then:

```bash
goodb migration rebase --onto main
```

It reads the lock of `main` from Git (without `--onto`, that of the default branch of `origin`, as it was fetched last),
numbers your files after those, replays everything and only then renames them. When the replay fails it names both files and
the lines, and changes nothing. If it stops half way, run it again. Without Git, `rebase --move <name>` puts one migration
after all the others.

## A Database That Already Has Its Tables

See [`baseline`](existing-databases.md#migrations-the-baseline). `mark <migration> --applied` records one migration without
running it, and `--forget` removes its record. Neither looks at the database. `--forget` is refused, and nothing changes,
when the history that would be left does not replay: the refusal names the migrations recorded after that one, and they
are forgotten first, from the last one back. The last record, and one without its file, can always be forgotten.
A migration of an earlier version of Goodb (a
`.json` file) is not read: drop its history table and take the database over with `baseline`. `mark --converted` records
[converted files](#upgrading-syntax-in-applied-migrations) again. Neither command creates a
SQLite database: a path without a file is refused, and so is a database in memory, which would lose the record.

### Upgrading Syntax In Applied Migrations

A trailing `;` at the end of a line stays accepted, so applied `.goml` files that end their statements in `;` keep their
hash and need no change. If an applied `.goml` file uses a form that a newer version removed (such as commas inside `{ … }`,
entity annotations outside `rules`, `Target(a: b)`, `std::now()`, or a data statement that writes or compares a reference directly as
`t.boss = 1` or `t.boss == 1`), convert it with `tooling/convert-annotations` and refresh
`migrations.lock` with `goodb migration lock`. Where the converter cannot tell a reference's key part (for example a
composite key with several own parts, or a target entity declared outside the folder), it prints a note on that line so
you can rewrite it by hand as `t.ref.<part> = …` (or `t.ref.<part> == …`), keeping `t.ref = null` as it is.
Then, on each database that applied a converted file, record it again:

```sh
goodb migration mark --converted --connection "…"
```

Run it before any `apply`: until then `apply` stops with `ORM240` and runs nothing, a new migration neither. A deployment
that runs `apply` alone needs this command before it once, on each database that has a history; on a new database there is
nothing to record, and it is refused.

It takes every applied migration whose file has another hash (`ORM240`) and writes the new hash into its record. Nothing
runs on the database, the order and the dates of the history stay, and no migration is pending at any moment. All of them
are written in one transaction, under the lock that `apply` takes, or none.

It first shows that nothing changed: the history keeps the SQL that each migration ran, and the SQL of the converted
file, for the same database, has to be that one. When one differs, nothing is recorded until you
[accept it by its name](#other-sql-in-this-version), and the message shows the statements that differ. Where SQLite rebuilds a table, what ran was decided by the database, so
the files are run on an empty database in memory, which can attach no file, and what that run writes is compared (the
highest number that a rebuilt table had given is left out). A CRLF is read as a LF, as in the hash, so another checkout
is no change.

What makes no SQL on this database is not compared, as `adopt`, the statements of a `declare` and the blocks of another
database. Look at the diff of your files before you record them.

It refuses, and writes nothing, when:

- there is no history where it looks, or the history has no migration: look at the connection and `--history-schema`;
- a record has no file (`ORM241`);
- a migration was recorded without SQL, by `mark --applied` or `baseline`. Look at what changed in its file, and then
  take it as it is by name: `--accept init,add_email`. The history still has no SQL of it, so the next
  `mark --converted` asks again;
- the SQL of a file is not the one that ran: [look at the two, and accept it by name](#other-sql-in-this-version);
- a rebuild cannot be reproduced on an empty database, as where a `sql` block fails there or needs what only your database
  has. A `VACUUM` in a `sql` block before the rebuild fails there too. Where it runs and gives other SQL, because the
  database has an index or a trigger that no migration makes, or a column with a computed default was added to a table
  with rows, it is a difference as the one above;
- a migration removes a constraint by its name and the SQL that ran does not show that `DROP CONSTRAINT` of that table:
  it was not there, the table was rebuilt, or the line is new in the file. So is one of a constraint that no migration
  makes, where SQLite needs the run on an empty database.

`--accept` makes up for none of the others, and a name that needs no acceptance is an error.

#### Other SQL In This Version

A newer version may write other SQL for the same file, as for a view whose sum is computed once now. `mark --converted`
cannot tell that from a change of yours, so it shows each statement that differs, as applied and of the file now, and the
command that accepts the migration:

```sh
goodb migration mark --converted --accept add_totals --connection "…"
```

Where the file has a change of yours, restore it, and write a new migration. Where only the version differs, accept it.
The differences are shown again, and the history holds the SQL of this version from then on, so that the next
`mark --converted` needs no `--accept` for it. The other migrations are still compared. When several need it, for this or
because they have no SQL, the command names them all: look at each before you run it.

It runs nothing in the database. A view, an index or a check that was made with the old SQL stays as it is, and
`goodb migration status` tells whether a view or an index is still what the schema says. It does not compare the condition
of a check.

#### By Hand

For what `mark --converted` refuses and `--accept` does not take, when you know that nothing changed, record the history again one by one, which
touches no table and no row. Do not begin while `status` gives `ORM241` for a record without its file:
`mark --applied` cannot record that one again.

1. From the last recorded migration back to the first converted one, run `goodb migration mark <name> --forget` for every
   one, converted or not.
2. Run `goodb migration mark <name> --applied` for each of them, in the order of the files.

Run no `apply`, nor a deployment that does, until all are marked again. `mark --applied` records a migration after those
already recorded, so a converted one cannot come back before a later one that needs it, and the history keeps its order
only when the later ones are forgotten too. A forgotten migration is pending: `apply` could run it a second time, and
insert its data again.

With `0001_init`, `0002_add_email`, which needs `0001_init`, and `0003_add_tag` applied, and only `init` converted:

```sh
goodb migration mark add_tag --forget
goodb migration mark add_email --forget
goodb migration mark init --forget

goodb migration mark init --applied
goodb migration mark add_email --applied
goodb migration mark add_tag --applied
```

Name the database as for `apply`, with `--connection`.

## Status In CI

```bash
goodb migration status --check --strict
```

Without a connection it looks at the files and, when there is a project, for drift. It ends with 1 when something diverged,
with `--check` also when something is pending or drifts, when a declared function is missing, or when drift could not be
looked at. With `--strict` it ends with 1 also when it gives a warning or an error, such as a `todo` left in a file, another permissive policy on a table of
PostgreSQL, a `NOT VALID` constraint on PostgreSQL, a stale hash in `migrations.lock`, a SQLite file that is not there, or an `sql` block that is left out or runs in
another order, and one line more on standard error says so. `status` only reads: it
takes no lock and creates no table, so it answers while an `apply` runs. Nor does it create a SQLite file that is not
there: of a path it warns, and says that everything is pending; of a `file:` URI or `|DataDirectory|` it fails.

Alongside the migration history, `status` checks the live database catalog for the policies (`ORM554`), indexes (`ORM574`),
foreign key delete rules and referenced keys (`ORM598`), and constraints (`ORM645`) declared by the applied migrations
(collection tables included; `external` entities are left out, except for their columns via `ORM436`). Primary keys and
`@unique` constraints are matched by their columns in order, and foreign keys by their local columns, target table, and
target columns, so a constraint that matches under another name is not reported missing. On PostgreSQL,
a primary key or `@unique` that the database has as `DEFERRABLE`, whatever its `INITIALLY` says, is another one and is
reported with them, and so is a [`postgres::no_overlap`](#periods-that-do-not-overlap). Checks (`@check`, `@one_of`,
`@length`, `@min`, …, and database-specific `@postgres::check` / `@sqlite::check`) are matched by name alone — their
expression text is never compared, and a missing check notes how to pin an existing one with `name:`, or on PostgreSQL
[how to rename it](existing-databases.md#a-check-that-has-another-name). Each missing
constraint is reported as `Diverged` (`ORM645`) with the PostgreSQL `ALTER TABLE … ADD CONSTRAINT` statement or SQLite
table-rebuild instructions that restore it; `apply` and `baseline` print the same findings as warnings/notes without
refusing. A table or a column of the applied migrations that is not in the database is told in one line for each table, with the
migration that made it (`ORM665`, `Diverged`), and nothing else is said of it: no policy, index, delete rule or
constraint. What a table that is there lost with it is still told as its own: a foreign key to a table that is gone,
or a policy that read a column that is gone. No `CREATE TABLE` is
written: whether the data is gone or the script never ran is for you to know. `mark --applied` records without looking
for the tables, so `status` tells it after that too. On PostgreSQL, a constraint that exists as `NOT VALID` produces a warning (which fails `--strict`) with the
`ALTER TABLE … VALIDATE CONSTRAINT` command. With a project, so does a [`@pure`](custom-types-and-database-features.md#a-pure-function) function that it has as `VOLATILE`, with the
`ALTER FUNCTION … STABLE` command; `--check` does not fail for it, and `apply --project` ends with the same warning. Column types, nullability, defaults, check expressions, and extra constraints
present only in the database are not compared, so other changes made by `sql` or by hand go unseen.

When there is no `--project` and the current folder does not hold exactly one project, `status` still works, and says
`Drift: not checked`.

## Exit Codes

`0` when the command did what was asked, `status` with `Pending`, `Drift` or warnings too (without `--check` or `--strict`):
read the `State:` line.
`130` when it was cancelled. Any other code comes with a message on standard error: an unknown command or option, a missing
connection, a project that cannot be found, built or loaded, a folder of migrations that is not there, a database that cannot
be reached, a refused command, a `Diverged` history, or a warning or an error under `status --strict`.

## What The Tool Cannot Load

| Message | What to do |
| --- | --- |
| `has no Goodb schema` | Run it for the project that has the `.goql` files, or one that refers to it |
| `was built against Goodb.Abstractions …` | Install the same version of `Goodb.Tool` as the project's Goodb packages (or from the same sources in local development) |
| `was built with Goodb.Abstractions …`, `may have been built with another version of Goodb` | Build the project, or the one that is named, again with packages of the version of the tool |
| `which the tool cannot load` | The project targets a newer .NET than the tool runs on, or not .NET at all |

The check of `Goodb.Abstractions` compares versions with their prerelease part, so `0.1.0-alpha.1` is not
`0.1.0-alpha.2`. The commit a build comes from is not compared: builds of the sources that give the same version are not
told apart, so install the tool again when you update the sources. An assembly built before the schema carried its `.goql`
text is refused: build it again.

## Limits

- There are no down migrations.
- `baseline` compares the tables and columns that the migrations make by name, not by type, except a column that
  [the database computes](#computed-members-that-the-table-keeps). Those of
  [external entities](#external-entities) and [external views](#external-views) are held to their types too.
- A script cannot rebuild a SQLite table, nor remove a constraint by name on SQLite.
