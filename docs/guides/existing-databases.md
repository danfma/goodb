# Existing Databases

A schema can be written over a database that already has its tables, under names you cannot change. This guide says how to give
the names, how to hand the database to migrations, and what is still not possible.

## Names

Without saying anything, a module is a database schema, an entity a table and a member a column, each under the `snake_case`
of its GoodbQL name.

```goql
module shelf

@table("tbl_writers")
entity Writer {
  id: Int @primary @column("writer_pk")
  name: String @column("full_name")
  works: Set<Work>
}

@table("tbl_works")
entity Work {
  id: Int @primary
  title: String
  writer: Writer @column("author_ref")
}
```

| What | How | Without it |
| --- | --- | --- |
| Table | `@table("…")` before the entity | The entity name |
| Column of a value | `@column("…")` after its type | The member name |
| Column of a reference | `@column("…")` after its type | `<reference>_id` |
| Constraint | `name: "…"` in its annotation | Derived from the table and columns |
| Foreign key of a reference | `@foreign_key(name: "…")` after its type | `<table>_<column>_fkey` |

A name given this way is used exactly as written, in every statement. The C# names do not change: `Work.Writer` (a `WriterKey`) above reads
`author_ref`. On PostgreSQL the table is in the schema of its module (`"shelf"."tbl_works"`). SQLite has no schemas: there the
table is `"tbl_works"`, and an entity without `@table` is `"shelf.work"`
([SQLite table names](custom-types-and-database-features.md#table-names-on-sqlite)).

### Schemas

The PostgreSQL schema can be named too, for the module or for one table:

```goql
module sales @schema("public")

@table("tb_customers", schema: "legacy")
entity Customer {
  id: Int @primary
  orders: Set<Order>
}

@table("tb_orders")
entity Order {
  id: Int @primary
  customer: Customer
}

entity Note {
  id: Int @primary
}
```

| Entity | PostgreSQL | SQLite |
| --- | --- | --- |
| `Customer` | `"legacy"."tb_customers"` | `"tb_customers"` |
| `Order` | `"public"."tb_orders"` | `"tb_orders"` |
| `Note` | `"public"."note"` | `"public.note"` |

- `@table("t")` is the table, in the schema of the module; `schema:` names another, and may be written alone.
- The C# namespace still comes from the name of the module, here `Sales`.
- References work across schemas, foreign keys included.
- Each file of the module that declares entities has to write the same `@schema("…")` after the name of the module (`ORM100`). A file of
  queries and mutations alone may leave it out.
- Two entities that come to one table on either database are a build error (`ORM013`): two-part names that differ only
  in the schema are one table on SQLite. A project that
  [runs on PostgreSQL alone](custom-types-and-database-features.md#a-schema-that-runs-on-postgresql-alone) says so in
  `<GoodbDatabases>` and keeps both.

## What Has To Fit

Goodb does not read the database to check it against the schema, so these are yours to check:

- **Members.** Declare a member for each column you read or write. Other columns are left alone, and get on insert what the
  database gives them.
- **`NULL`.** A column that may hold `NULL` needs a member marked `?`. Reading a `NULL` into any other member fails.
- **Keys.** Mark a key that the database generates (`serial`, `GENERATED ALWAYS` or `BY DEFAULT AS IDENTITY`) with
  `@generated`, and an insert leaves it out. Any other key is assigned by the insert. An import that writes its own keys
  says `overwrite`, and afterwards, on PostgreSQL, moves the sequence:
  `SELECT setval(pg_get_serial_sequence('"schema"."table"', 'id'), (SELECT max("id") FROM "schema"."table"));`.
- **Defaults and versions.** An insert leaves a `@default` to the `DEFAULT` of the table, which
  [has to have it](#defaults-that-the-table-has-to-have). Goodb writes a `@default(session.x)` and counts a `@concurrency` member
  itself, and neither needs anything from the table.
- **Types.** Use the GoodbQL type whose column type is that of the database. The types Goodb creates are in the
  [schema basics](schema-basics.md); on SQLite, read [the formats](#sqlite-formats) below.
- **Other column types.** On PostgreSQL, a column of another type is said with
  [`@postgres::column_type`](custom-types-and-database-features.md#column-types): a `Uuid` kept in text is
  `id: Uuid @primary @postgres::column_type("varchar(36)")`, and its values have to be in lower case. The baseline does not
  check it. Once the values are sound, removing the annotation gives a migration that turns the column into `uuid`, with the
  columns that refer to it.

## References

A single reference holds the key of its target, in one column for each member of that key, and needs no foreign key in the
database to be queried: filters, shapes and collections join on the columns. With a key of one member, declare the reference with the type of the target and name its column:

<!-- example:goql
entity Writer {
  id: Int @primary;
}
-->
<!-- example:wrap
entity Work {
  id: Int @primary;
  /* block */
}
-->
```goql
writer: Writer @column("author_ref")
```

A foreign key that the database has under another name keeps it when the reference says so:

<!-- example:goql
entity Student {
  id: Int @primary
}

entity Room {
  id: Int @primary
  tenant_id: Int
  code: String

  rules {
    unique(tenant_id, code)
  }
}
-->
```goql
entity Booking {
  id: Int @primary
  tenant_id: Int
  student: Student @foreign_key(name: "fk_booking_student") @when_deleted(delete)
  room: Room by (tenant_id shared, code) @foreign_key(name: "fk_booking_room")
}
```

Migrations, `baseline` and `status` find a foreign key by its columns and its target, whatever its name is, so nothing fails
without the annotation. But a migration that changes the delete rule makes the key again, and then it has the name of the
schema: without `@foreign_key`, the derived one.

- **PostgreSQL.** A name that is given, changed or removed later renames the key. `baseline`, `status` and `apply` remark a
  key whose name is not the one that `@foreign_key` gives, with the `ALTER TABLE … RENAME CONSTRAINT` that corrects it.
- **SQLite** renames no constraint. The new name is written when the table is next written again, and until then `status`
  says nothing of it. A script that drops the reference in the meantime stops, since it only knows the new name; `apply`
  finds the key.

A collection (`works: Set<Work>`) has no column of its own: it is the other side of the reference in `Work`.

`EnsureCreated` creates the schemas and tables that are missing and leaves a table that exists as it is, without adding
constraints to it, but for the [indexes](types-and-constraints.md#indexes) that it lacks. A role that may not create schemas can use `public`. Any other schema that the module names needs the
right to create schemas in the database, even when the schema is there: PostgreSQL asks for it before it looks.

## Tables Of Another Project

A table that another project owns, or that nobody here changes, is an
[`external entity`](custom-types-and-database-features.md#external-entities): it is mapped as any other, `EnsureCreated` and the migrations never
create, alter or drop it, and `apply`, `status` and `baseline` check that the declared columns are there
([`ORM436`](migrations.md#external-entities)). A view is an
[`external view`](custom-types-and-database-features.md#external-views), which is read and never written.

### Taking Over A Table That Has Row Level Security

A table was made by hand, with a policy that the application wrote. It is used as an external entity first, which takes no
policy, and row level security stays as its owner made it:

```sql
CREATE TABLE app.brand (tenant_id uuid NOT NULL, id uuid NOT NULL, color text NOT NULL, PRIMARY KEY (tenant_id, id));
ALTER TABLE app.brand ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON app.brand USING (tenant_id = current_setting('app.tenant_id')::uuid);
```

```goql
module app

@table("brand")
external entity Brand { tenant_id: Uuid; id: Uuid; color: String; rules { primary(tenant_id, id) } }
```

**1. Declare the entity as your own, with its policy.** Take `external` out:

```goql
module app

session tenant_id: Uuid @setting("app.tenant_id")

@table("brand")
entity Brand {
  tenant_id: Uuid
  id: Uuid
  color: String

  rules {
    primary(tenant_id, id)
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

**2. Run `goodb migration create`.** `adopt` says that the table is there, and makes nothing in it. The policy is another
statement, which makes it:

<!-- example:goml
create module app;

external @table("brand") entity Brand {
  tenant_id: Uuid;
  id: Uuid;
  color: String;

  rules {
    primary(tenant_id, id);
  }
}
-->
```goml
module app

create session tenant_id: Uuid @setting("app.tenant_id")

adopt @table("brand") entity Brand {
  tenant_id: Uuid
  id: Uuid
  color: String

  rules {
    primary(tenant_id, id)
  }
}

alter entity Brand {
  add postgres::policy(tenant_id == session.tenant_id)
}
```

**3. Drop the policy of before in the same file.** PostgreSQL joins permissive policies with `OR`, so one that stays widens
the new one, and the program refuses a role that it applies to. Add at the end:

```goml
postgres::sql { DROP POLICY tenant_isolation ON app.brand; }
```

**4. Apply.** The new policy comes and the old one goes in one transaction, so no other connection sees the table without
either. `goodb migration apply` names, as a warning, each permissive policy that is left on a table with a policy of the
schema, and `status` does too.

When the table **has the policy of Goodb already**, as one that another project of Goodb made, the `alter` fails, for the
name is taken, and nothing is applied. Take the `alter` out and write the policy in the `rules` block of `adopt`:
`adopt @table("brand") entity Brand { … rules { primary(tenant_id, id); postgres::policy(tenant_id == session.tenant_id) } }` says that it is there.

A `policy`, which is for every database, is not held by SQLite: the `alter` is refused there (`ORM243`), as any migration that
brings one. `postgres::policy` runs there without the isolation.

When an `adopt` **says a policy that the table does not have**, as in a file that is applied already, nothing makes it.
`apply` warns, `status` answers `Diverged` (`ORM554`), and the program refuses to run over the table. All of them name the
command whose script has the statements, in comments:

```bash
goodb migration script --provider postgres --from 2 --to 2
```

Run the three statements of the policy, `ALTER TABLE`, `CREATE POLICY` and `COMMENT ON POLICY`, out of their comments. The
comment on the policy is how Goodb knows it for that of the schema.

### Taking Over An Index

An index that the database has, and that the schema declares after the history began, is written by `create` as
`add index(…)`. Write `adopt` in place of `add`: `apply` checks that the index is that one and runs nothing
([adopting an index](migrations.md#adopting-an-index)). `baseline` is only for a database without history.

### Taking Over A Computed Column

A column that is `GENERATED ALWAYS AS (…) STORED` in the database is a
[computed member with `@stored`](types-and-constraints.md#a-computed-member-that-the-table-keeps), with the same computation in GoodbQL
and `@column("…")` where the name is another one. `baseline` compares what it computes. With a history already begun, write
`adopt` in place of the `add` of `create`
([in migrations](migrations.md#computed-members-that-the-table-keeps)). One that is `VIRTUAL` is not taken: leave it out of the schema, or
make it `STORED`.

## Migrations: The Baseline

A first migration creates every table. On a database that already has them, record it as applied instead of running it.

Write the first migration with the tool, then record it ([the tool](migrations.md) reads the schema of your project):

```bash
goodb migration create --name init
goodb migration baseline --connection "Host=…;Database=…"
```

The baseline writes only the history: `"goodb"."migration_history"` on PostgreSQL, `goodb_migration_history` on SQLite.
`--through <n>` records the migrations up to that number; without it, the first one.

- It **refuses** (`ORM250`), changing nothing, when the history already has a migration, or when a table or a column that
  those migrations give is not in the database. The message names each one. Names are compared exactly, case included, and a
  view is not a table.
- It **lists**, without refusing, each constraint of the recorded migrations that the database lacks — primary keys,
  `@unique`, checks (`@check`, `@one_of`, `@length`, `@min`, …, `@postgres::check`, `@sqlite::check`), and foreign keys
  (with or without `@when_deleted`, collection tables included) — together with the PostgreSQL `ALTER TABLE … ADD CONSTRAINT`
  statement or SQLite table-rebuild instructions that add it. Primary keys and `@unique` are compared by their columns
  in order, and foreign keys by their local columns, target table, and target columns, so one that matches under another
  name is not reported missing. On PostgreSQL, a primary key or `@unique` that the database has as `DEFERRABLE`, whatever
  its `INITIALLY` says, is listed with them as another one, since `on conflict` does not take it. Checks are compared by
  name alone (their text is never compared, and a missing check
  notes how to pin an existing one with `name:`, or [how to rename it](#a-check-that-has-another-name)). `status` reports each missing constraint as `Diverged` (`ORM645`) and
  `apply` warns of it until the database has it; on PostgreSQL, a constraint that exists as `NOT VALID` is a warning
  with `ALTER TABLE … VALIDATE CONSTRAINT`. No later migration creates missing baseline constraints. A later migration
  that renames or removes a `check`, a `unique` or a key looks for it by name (a `unique` or a key also by its columns),
  and fails when it finds none.
- It **lists** too, without refusing, each table that the policy of its entity does not hold: the policy is missing, is not
  the one of the schema, or row level security is off. The program refuses to run over such a table. Run the statements of
  that policy that `goodb migration script` gives, after dropping one of that name if it is there. It also names the other
  permissive policies of the table, which widen that of the schema, with the roles they are for. Whether one of them
  applies to the role of the program is what the program asks, when it starts to use the table. See
  [a table whose policy is for a role](#a-table-whose-policy-is-for-a-role) and [multi-tenancy](multi-tenancy.md#migrations).
- It **lists** too, without refusing, each index of the recorded migrations that is not in the database, or is another one,
  with what differs and the statement that makes it. `status` goes on saying it (`ORM574`) until the database has it. The
  condition of a partial index is compared too, and one that differs is listed with both
  ([what is](migrations.md#what-is-compared-of-an-index)); `status` goes on warning of it.
- It **lists** too, without refusing, each foreign key whose `ON DELETE` rule, time of its check or referenced key
  differs from the schema, with what to run. On PostgreSQL that is an `ALTER TABLE` statement with the name that the key
  has in that database. On SQLite it is how to rebuild the table: run `PRAGMA foreign_keys = OFF` before `BEGIN`,
  rebuild inside the transaction with the printed clause, run `PRAGMA foreign_key_check`, `COMMIT`, and run
  `PRAGMA foreign_keys = ON` after `COMMIT`. Where only the time differs, the key is altered and keeps all else that it
  says. One that is made again keeps the `ON DELETE` rule and the time that the schema does not declare, and the message
  says what else it would lose, as an `ON UPDATE`, and which columns a delete no longer sets to null. `status` reports
  the mismatch as `Diverged` (`ORM598`) with the same instructions until the database matches (a foreign key that is
  missing altogether is reported as `ORM645` above).
- **What the database says of a foreign key and the schema does not** is at most a remark of `baseline` and `status`,
  and never a failure: `ON DELETE CASCADE`, `SET NULL` or `RESTRICT` without `@when_deleted`, and
  `DEFERRABLE INITIALLY DEFERRED` without `@checked_at(commit)`. (`DEFERRABLE INITIALLY IMMEDIATE` is checked by each
  statement, as a key that is not deferrable.) A later migration may declare it, or replace it, and no row is lost:
  - On PostgreSQL, one that changes the time alone keeps an `ON DELETE` rule that only the database has. One that
    changes `@when_deleted` makes the key again as the schema declares it.
  - On SQLite the table is rebuilt, and that is refused with `ORM249` where it would lose something that only the
    database has and the migration does not replace. So `@when_deleted` cannot be added alone to a key that the database
    defers, nor `@checked_at` added to, or taken from, one with an `ON DELETE` rule that the schema does not declare.
    Declare both in the same migration, as `alter team: Team @when_deleted(delete) @checked_at(commit)`.
- **Rows and then an `alter`, on PostgreSQL.** Where no entity of the schema has `@checked_at(commit)`, Goodb does not
  know that a key of the database is deferred. A migration that writes rows of such a table with a data statement and
  alters the table after it is then refused with `55006` (`pending trigger events`). Declare `@checked_at(commit)` on
  the reference in an earlier migration, or write `postgres::sql { SET CONSTRAINTS ALL IMMEDIATE; }` between the two.
- It lists each [default that the table lacks or has otherwise](#defaults-that-the-table-has-to-have).
- It **does not compare** types or nullability of the columns, the expression text of a check constraint, or
  extra constraints present only in the database.
- Rows are not read, and `sql` and data statements of the recorded files do not run.

After it, `status` and `apply` go on from the next migration.

### A Table Whose Policy Is For A Role

The application wrote the policy, and for its own role alone:

```sql
CREATE TABLE app.note (id uuid NOT NULL PRIMARY KEY, tenant_id uuid NOT NULL, body text NOT NULL);
ALTER TABLE app.note ENABLE ROW LEVEL SECURITY;
CREATE POLICY tenant ON app.note TO app USING (tenant_id = current_setting('app.tenant_id')::uuid);
```

Write the entity with the policy **without `to:`**:

```goql
module app

session tenant_id: Uuid

entity Note {
  id: Uuid @primary
  tenant_id: Uuid
  body: String

  rules {
    postgres::policy(tenant_id == session.tenant_id)
  }
}
```

`baseline` records the first migration, says that the table is not held by `note_policy`, and names `"tenant" for "app"`.
`status` is then `Diverged` (`ORM554`), and the program refuses the table. The database goes on holding the role `app` to
the policy of before.

**Exchange the two policies in one transaction**, as the owner of the table, so that no connection sees it without either. The
three statements after the `DROP` are those of `goodb migration script --provider postgres --from 1 --to 1`:

```sql
BEGIN;
DROP POLICY tenant ON app.note;
ALTER TABLE "app"."note" ENABLE ROW LEVEL SECURITY;
CREATE POLICY "note_policy" ON "app"."note" USING ("tenant_id" = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid)) WITH CHECK ("tenant_id" = (SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid));
COMMENT ON POLICY "note_policy" ON "app"."note" IS 'goodb: "tenant_id" = (SELECT NULLIF(current_setting(''app.tenant_id'', true), '''')::uuid)';
COMMIT;
```

`status --strict` then says `State: UpToDate` and ends with 0. A session of the role `app` reads the rows of its tenant, the
same as before, and the program accepts the table.

**Why it is for every role.** A policy with `to:` adds rows for its role. With one of them alone, every other role with a
grant reads no row, and nothing says so, so an entity needs a policy without `to:` (`ORM521`). It says which rows a session
has, whoever connects. What changes is for the other roles: one that has `SELECT` on the table read nothing before, and now
reads the rows of the tenant that it sets. Look at the grants of the table before the exchange. A role that needs more than
its tenant has [a policy with `to:` beside it](multi-tenancy.md#a-role-that-serves-every-tenant).

Where the policy of before reads another setting, name it: `session tenant_id: Uuid @setting("my.tenant")`.

### A Check That Has Another Name

PostgreSQL names a check without a name `orders_status_check`, where Goodb looks for `orders_status_oneof`. `name:` in the
schema keeps the name of the database, but a check of a scalar is in every table that uses it, and each has another name:

<!-- example:goql
module app
-->
```goql
scalar Status extending String @one_of("Open", "Closed")

@table("orders")
entity Order {
  id: Uuid @primary
  status: Status
}

@table("invoices")
entity Invoice {
  id: Uuid @primary
  status: Status
}
```

Where the database has a check over the same column that no declaration names, `ORM645` gives the statement that renames
it, `ALTER TABLE … RENAME CONSTRAINT <existing> TO <declared>`, which reads no row. **Goodb does not compare the
conditions: compare them before you run it.** If they do not say the same, add the check with the other statement.
No such statement is given for a `check(…)` of `rules`, nor for a check of a member that reads another column too: rename
those by hand, or keep their name with `name:`.

To rename them with a migration, ask for the old name first, since a database that the migrations made never had it:

```goml
postgres::sql {
  DO $$ BEGIN
    IF EXISTS (
      SELECT FROM pg_constraint
      WHERE conrelid = 'app.orders'::regclass AND conname = 'orders_status_check'
    ) THEN
      ALTER TABLE app.orders RENAME CONSTRAINT orders_status_check TO orders_status_oneof;
    END IF;

    IF EXISTS (
      SELECT FROM pg_constraint
      WHERE conrelid = 'app.invoices'::regclass AND conname = 'invoices_status_check'
    ) THEN
      ALTER TABLE app.invoices RENAME CONSTRAINT invoices_status_check TO invoices_status_oneof;
    END IF;
  END $$;
}
```

SQLite renames no constraint, and `ORM645` gives no such statement there: write the table again with the declared name, as
the message says.

### Defaults That The Table Has To Have

An `insert` that leaves out a member with `@default`, or a collection in a column, leaves the column to the `DEFAULT` of the table. A
table that Goodb made has each one. One that you adopt may have none, or another one, and then a row gets what the table says:
an optional column stays empty, and a required one fails.

`baseline`, `apply` and `status` say each such column (`ORM645`), with the statement that corrects it. It changes no row:

```sql
ALTER TABLE "app"."notes" ALTER COLUMN "kind" SET DEFAULT 'plain';
```

- SQLite changes no default in place, so the message has the steps to write the table again.
- Defaults are compared by the value that they give, and not by their text: `CURRENT_TIMESTAMP` is `now()` on PostgreSQL, and
  `ARRAY[]::text[]` is the empty list. Goodb calls no function of yours to compare; what it could not compare is a warning.
- On SQLite `CURRENT_TIMESTAMP` is another default than `now()`: it writes the time without its fraction.
- Nothing is asked of a member whose value Goodb writes itself: `@default(session.x)`, `@concurrency` and the order of a `List`. Nor
  is it of a key of SQLite that is the number of the row. For an `external` entity, `ORM436` refuses a missing default, and another
  `DEFAULT` (or an identity or generated column) is a warning in `status`, `apply` and `baseline`, without making `status` `Diverged`.

### A Unique Index Without A Constraint

Many databases keep columns unique by an index that no constraint owns:

```sql
CREATE TABLE app.records (id text PRIMARY KEY, a text NOT NULL, b text NOT NULL, c text NOT NULL);
CREATE UNIQUE INDEX ux_records_dedup ON app.records (a, b, c);
```

<!-- example:goql
module app
-->
```goql
@table("records")
entity Record {
  id: String @primary
  a: String
  b: String
  c: String

  rules {
    unique(a, b, c, name: "ux_records_dedup")
  }
}
```

A `unique` of the schema is a constraint, so `ORM645` says that PostgreSQL lacks it, and gives the statement that makes the
index the constraint. It builds nothing again, and `status --strict` is in order after it:

```sql
ALTER TABLE "app"."records" ADD CONSTRAINT "ux_records_dedup" UNIQUE USING INDEX "ux_records_dedup";
```

The constraint has the name that the schema says. If the index has another one, PostgreSQL renames it, and the message says so.

The index has to be what the constraint would make: valid, over the same columns in the same order, a `btree` with the
default order, collation and operator classes, with no condition, expression or `INCLUDE`, not `NULLS NOT DISTINCT`, and
not of a partitioned table or a part of one. For any other, the statement adds the constraint with an index of its own.
Where something else holds the name of the constraint, the message says what it is and why it does not serve. Rename it or take
it away first: until then the statement fails, with `42P07` where it is an index.

A `unique` with `where:` or `distinct_nulls: false` is an index for Goodb too, and is compared as one (`ORM574`). SQLite takes a
unique index for the constraint, and says nothing.

A database that an earlier version of Goodb migrated has a history of another shape (`ORM246`): drop that table, write the
first migration and record it with `baseline`.

## What Is Not Possible Yet

- **No schema generated from a database.** The `.goql` files are written by hand.
- **No conversion of values** that another tool stored in SQLite in another format, described below.

### SQLite Formats

SQLite stores what a program gives it, so each program has its own format. Goodb writes:

| Type | Stored as |
| --- | --- |
| `Decimal` | Text, such as `1.5` (a column declared numeric converts it, see below) |
| `Uuid` | Text, upper case with hyphens: `0F8FAD5B-D9CB-469F-A165-70867728950E` |
| `DateTime`, `LocalDateTime` | Text, `yyyy-MM-dd HH:mm:ss.ffffff`, a `DateTime` in UTC |
| `Date` | Text, `yyyy-MM-dd` |
| `Time` | Text, `HH:mm:ss`, followed by seven decimals when there is a fraction of a second |

A filter compares what is stored with what Goodb writes. So a value in another format may **read correctly and still not be
found**:

| Stored by another tool | Read | Found by `==` |
| --- | --- | --- |
| `Uuid` in lower case, without hyphens or as a 16-byte BLOB | Yes | No |
| `DateTime` with a `T`, an offset or no decimals, or as a Julian day number | Yes | No |
| `LocalDateTime` with a `T` | Yes | No |
| `Date` as a Julian day number | Yes | No |
| `Time` as `13:45` or `13:45:00.000000` | Yes | No |
| `DateTime` as seconds since 1970 | **No** | No |
| `Date` as `31/01/2024` or `2024-01-31 00:00:00` | **No** | No |
| `Decimal` as a number, in a column declared without a type | Yes | No |

A reference compares the same way, so a row that points to a key stored in another format is refused by the foreign key. To use
such a database, rewrite the values once into the formats above.

A `Decimal` column declared `NUMERIC`, `REAL` or `DECIMAL(…)` turns what Goodb writes into a floating-point number, which keeps
about 15 digits: `1234567890.1234567891` does not come back as it went. Declare the column as `TEXT` to keep every digit.
