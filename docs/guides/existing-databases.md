# Existing Databases

A schema can be written over a database that already has its tables, under names you cannot change. This guide says how to give
the names, how to hand the database to migrations, and what is still not possible.

## Names

Without saying anything, a module is a database schema, an entity a table and a member a column, each under the `snake_case`
of its GoodbQL name.

```goql
module shelf;

@table("tbl_writers")
entity Writer {
  id: Int @primary @column("writer_pk");
  name: String @column("full_name");
  works: Set<Work>;
}

@table("tbl_works")
entity Work {
  id: Int @primary;
  title: String;
  writer: Writer @column("author_ref");
}
```

| What | How | Without it |
| --- | --- | --- |
| Table | `@table("…")` before the entity | The entity name |
| Column of a value | `@column("…")` after its type | The member name |
| Column of a reference | `@column("…")` after its type | `<reference>_id` |
| Constraint | `name: "…"` in its annotation | Derived from the table and columns |

A name given this way is used exactly as written, in every statement. The C# names do not change: `Work.WriterId` above reads
`author_ref`. On PostgreSQL the table is in the schema of its module (`"shelf"."tbl_works"`). SQLite has no schemas: there the
table is `"tbl_works"`, and an entity without `@table` is `"shelf.work"`
([SQLite table names](goodbql-schema.md#table-names-on-sqlite)).

### Schemas

The PostgreSQL schema can be named too, for the module or for one table:

```goql
module sales @schema("public");

@table("tb_customers", schema: "legacy")
entity Customer {
  id: Int @primary;
  orders: Set<Order>;
}

@table("tb_orders")
entity Order {
  id: Int @primary;
  customer: Customer;
}

entity Note {
  id: Int @primary;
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
  in the schema are one table on SQLite.

## What Has To Fit

Goodb does not read the database to check it against the schema, so these are yours to check:

- **Members.** Declare a member for each column you read or write. Other columns are left alone, and get on insert what the
  database gives them.
- **`NULL`.** A column that may hold `NULL` needs a member marked `?`. Reading a `NULL` into any other member fails.
- **Keys.** Mark a key that the database generates (`serial`, `GENERATED ALWAYS` or `BY DEFAULT AS IDENTITY`) with
  `@generated`, and an insert leaves it out. Any other key is assigned by the insert. An import that writes its own keys
  says `overwrite`, and afterwards, on PostgreSQL, moves the sequence:
  `SELECT setval(pg_get_serial_sequence('"schema"."table"', 'id'), (SELECT max("id") FROM "schema"."table"));`.
- **Defaults and versions.** Goodb writes a `@default` value itself, and counts a `@concurrency` member itself, so neither
  needs anything from the table. Defaults of an existing table are not compared with the schema.
- **Types.** Use the GoodbQL type whose column type is that of the database. The types Goodb creates are in the
  [schema guide](goodbql-schema.md); on SQLite, read [the formats](#sqlite-formats) below.
- **Other column types.** On PostgreSQL, a column of another type is said with
  [`@postgres::column_type`](goodbql-schema.md#column-types): a `Uuid` kept in text is
  `id: Uuid @primary @postgres::column_type("varchar(36)");`, and its values have to be in lower case. The baseline does not
  check it. Once the values are sound, removing the annotation gives a migration that turns the column into `uuid`, with the
  columns that refer to it.

## References

A single reference holds the key of its target, in one column for each member of that key, and needs no foreign key in the
database to be queried: filters, shapes and collections join on the columns. With a key of one member, declare the reference with the type of the target and name its column:

```goql
writer: Writer @column("author_ref");
```

A collection (`works: Set<Work>`) has no column of its own: it is the other side of the reference in `Work`.

`EnsureCreated` creates the schemas and tables that are missing and leaves a table that exists as it is, without adding
constraints to it. A role that may not create schemas can use `public`. Any other schema that the module names needs the
right to create schemas in the database, even when the schema is there: PostgreSQL asks for it before it looks.

## Tables Of Another Project

A table that another project owns, or that nobody here changes, is an
[`external entity`](goodbql-schema.md#external-entities): it is mapped as any other, `EnsureCreated` and the migrations never
create, alter or drop it, and `apply`, `status` and `baseline` check that the declared columns are there
([`ORM436`](migrations.md#external-entities)).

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
- It **lists**, without refusing, the constraints that it does not find by name, such as a foreign key that is there under
  another name, or is not there at all. No later migration creates them. A later migration that renames or removes a `check`,
  a `unique` or a key looks for it by name (a `unique` or a key also by its columns), and fails when it finds none.
- It **lists** too, without refusing, each table that the policy of its entity does not hold: the policy is missing, is not
  the one of the schema, or row level security is off. The program refuses to run over such a table. Run the statements of
  that policy that `goodb migration script` gives, after dropping one of that name if it is there. It does not look at the
  roles of the policy, nor at the other policies of the table: the program does, when it starts to use the table. See
  [multi-tenancy](multi-tenancy.md#migrations).
- It **does not compare** types, nullability or defaults of the columns, nor what a constraint says.
- Rows are not read, and `sql` and data statements of the recorded files do not run.

After it, `status` and `apply` go on from the next migration.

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
