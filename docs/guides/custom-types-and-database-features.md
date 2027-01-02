# Custom Types And Database Features

Mapping C# types with `@csharp`, database and column names, PostgreSQL column types, PostgreSQL-only schemas, external entities and views, database functions, and PostgreSQL extensions.

## Types Of Your Own In C#

A `scalar` may name a C# type of yours. The generated code then has that type wherever it had the type of the base. The
database does not change: the column, its constraints and the migrations are those of the base.

<!-- example:csharp
using Goodb.Abstractions.Mapping;

namespace Domain
{
    public readonly record struct Email(string Value)
    {
        public static Email From(string value) => new(value);
    }

    public enum TicketState
    {
        Open,
        Closed,
    }
}

namespace App.Persistence
{
    public sealed class EmailConverter : IDatabaseConverter<Domain.Email, string>
    {
        public static Domain.Email FromDatabase(string value) => Domain.Email.From(value);
        public static string ToDatabase(Domain.Email value) => value.Value;
    }

    public sealed class StateConverter : IDatabaseConverter<Domain.TicketState, string>
    {
        public static Domain.TicketState FromDatabase(string value) => value == "closed" ? Domain.TicketState.Closed : Domain.TicketState.Open;
        public static string ToDatabase(Domain.TicketState value) => value == Domain.TicketState.Closed ? "closed" : "open";
    }

    public readonly record struct Code(string Value) : IDatabaseConverter<Code, string>
    {
        public static Code FromDatabase(string value) => new(value);
        public static string ToDatabase(Code value) => value.Value;
    }
}
-->
```goodbql
scalar Email extending String @csharp("Domain.Email", converter: "App.Persistence.EmailConverter")
scalar State extending String @one_of("open", "closed") @csharp("Domain.TicketState", converter: "App.Persistence.StateConverter")
scalar Code extending String @max_length(3) @csharp("App.Persistence.Code")   # the type is its own converter
```

The first argument names the type, and `converter:` the class that converts it; without `converter:`, the type converts
itself. Both are full names of C# types, without `global::`, type arguments or `?` (`ORM395`). The value type needs at
least the accessibility of the generated types (`public`, or `internal` under
`<GoodbAccessibility>internal</GoodbAccessibility>`), while a separate `converter:` class may be `internal` in the same
assembly (or visible through `InternalsVisibleTo`) under either accessibility. `@csharp` goes on a `scalar` only, with
no database before it.

The converter implements `IDatabaseConverter<TValue, TDatabase>` of `Goodb.Abstractions.Mapping`, where `TDatabase` is the
C# type of the base in the table of [Value Types](schema-basics.md#value-types):

```csharp
using Goodb.Abstractions.Mapping;

namespace App.Persistence;

public sealed class EmailConverter : IDatabaseConverter<Domain.Email, string>
{
    public static Domain.Email FromDatabase(string value) => Domain.Email.From(value);

    public static string ToDatabase(Domain.Email value) => value.Value;
}
```

- The interface is demanded. A type that does not implement it, or implements it for another pair of types, is `CS0311` of
  the C# compiler, which names it. A `static class` cannot implement an interface: write a `sealed class`.
- The converter may stand beside the persistence, so that the project of your domain needs no reference to Goodb.
- The generated code calls `FromDatabase` and `ToDatabase` directly, without reflection or boxing. It calls them by name on
  the converter, so they are public members of it, as above, and not explicit implementations of the interface.
- Both are pure: the same input gives the same output, and nothing else happens. One value may be converted more than once.
- A user's `enum` is a type like any other, as `State` above: its converter says the word that each value is stored as.

### Where The Type Is Used

Members of the scalar have your type in entities, keys and foreign keys, the key type of a composite key, results, shapes,
`into` records, `returning`, `with` bindings, `let`, and the value of `min` and `max`. An optional one is `Email?`, for a
class and for a struct, and null never reaches the converter. What a `with` binding holds is optional only where the member
that it returns is.

A unit of any file of the module declares a parameter with the name of the scalar (or an alias of it), and it then has your
type: `email: Email`, `email: Email? = null`, `ids: List<Email>`. A list holds no null: one is refused when the statement
is bound. A parameter declared with the base, such as `email: String`, stays a `string` and is bound as it is.

A session value declared with the scalar (`session tenant: TenantId`) has your type in the record that opens a session and
in what a unit selects. An item of a `Map` of entities has the types of its members. A collection that is read from an
entity, such as `Set<String>(from: Contact, value: email)`, holds values of the base that it is declared with.

`@csharp` and `@postgres::column_type` go on one scalar: the converter gives the value of the base, and the SQL casts it to
the type of the column.

In the database everything is that of the base: comparisons, ordering, checks, defaults, and the literals of a unit
(`where t.state == "open"`). What is computed, such as arithmetic, a text function, `sum`, `average` or a function of the
database, has the type of the base. `??` and a conditional keep your type when each value is of that type or a literal, and
the result is still of the base. With a literal beyond it, as in `u.level ?? 3000000000` where `Level` is over `Int`, the
result is a `long`, not a `Level`.

### What Your Type Has To Do

- A type that is a key, an element of a `Set` or the key of a `Map` compares with `Equals` and `GetHashCode`, so it has to
  have value equality, as a `record` has. A class that compares by reference makes two entities of one row differ.
- What `FromDatabase` or `ToDatabase` throws reaches the caller as it is. A value in the table that your type refuses, such
  as one that another program wrote, throws when it is read.

### What Is Refused

| Number   | What                                                                                                 |
| -------- | ---------------------------------------------------------------------------------------------------- |
| `ORM395` | A name of `@csharp` that is no qualified C# name.                                                     |
| `ORM396` | A collection of values (member or parameter) whose element or key is a scalar with `@csharp`.         |
| `ORM397` | A scalar declared by several files of a module, which do not agree on its base, C# type or converter. |
| `ORM398` | A parameter of a scalar of an integer with `@csharp` after `skip` or `take`.                          |

The build does not look the types up, and neither does the language server: it says nothing of a type that does not exist.
The C# compiler does.

### Keys Of A Type Of Your Own

The column of a key of your type is that of the base of the scalar, so the database fills it as it fills any other: say the
type of the column by what the scalar extends.

<!-- example:csharp
using Goodb.Abstractions.Mapping;

namespace Domain
{
    public readonly record struct UserId(long Number)
    {
        public static UserId From(long value) => new(value);
    }
}

namespace App
{
    public sealed class UserIdConverter : IDatabaseConverter<Domain.UserId, long>
    {
        public static Domain.UserId FromDatabase(long value) => Domain.UserId.From(value);
        public static long ToDatabase(Domain.UserId value) => value.Number;
    }
}
-->
```goodbql
scalar UserId extending Long @csharp("Domain.UserId", converter: "App.UserIdConverter")

entity User { id: UserId @primary @generated; name: String }
entity Badge { id: Long @primary @generated; owner: User }

mutation add_user(name: String) { insert User u { u.name = name } }
mutation import_user(id: UserId, name: String) { insert User u { overwrite u.id = id; u.name = name } }
mutation add_badge(owner: User) { insert Badge b { b.owner = owner } }
query badges_of(owner: User) { from b in Badge where b.owner == owner select b }
```

`UserId` is yours. It needs not look like what is stored: `usr_42` over the number 42 works, as the converter says it.

```csharp
public sealed class UserIdConverter : IDatabaseConverter<Domain.UserId, long>
{
    public static Domain.UserId FromDatabase(long value) => Domain.UserId.From(value);

    public static long ToDatabase(Domain.UserId value) => value.Number;
}
```

| | In the database | In C# |
| --- | --- | --- |
| `User.id` | `bigint GENERATED ALWAYS AS IDENTITY`; `INTEGER PRIMARY KEY` on SQLite | `Domain.UserId` |
| `Badge.id` | the same | `long` |
| `Badge.owner` | `owner_id`, `bigint` (`INTEGER` on SQLite) | `Owner`, a `UserKey` (wrapping `Domain.UserId`) |

- `add_user` gives the whole `User`, as every `insert` without `returning` does, and its `Id` is a `Domain.UserId`.
  `returning u.id` gives the `Domain.UserId` alone.
- A `with` binding holds the generated key, which a later `insert` takes:
  `with user = (insert User u { u.name = name }) insert Badge b { b.owner = user }`.
- `matched by … else` and `returning` work as with a key of the language.
- `session.GetAsync(new UserKey(id))` takes a `UserKey` (whose `Id` is `Domain.UserId`) and infers `User`. Passing a raw number or another entity's key is a compile error.
- `overwrite` writes a key that exists already. On PostgreSQL it does not move the sequence:
  [see what to do after an import](mutations.md#writing-over-a-filled-value).
- [`b.owner == owner`](shapes-joins-and-subqueries.md#a-reference-compared-with-its-key) compares the foreign key.

Two things are not possible:

- **`@generated` over a `String` or a `Uuid`** is `ORM155`: only `Short`, `Int` and `Long` are filled by the database. Give
  such a key yourself.
- **A C# type of several columns.** A scalar is one column. For a key of several, declare a
  [composite key](references-and-collections.md#references-to-a-composite-key): its parts may each have a type of yours.

## Database Names

A module is a database schema, an entity a table and a member a column. The names are the `snake_case` of the GoodbQL ones
(see [naming](naming-and-generated-code.md)).

- `@table("…")` before an entity names its table, as written: `@table("recent_posts") entity RecentPost { … }`.
- `@column("…")` after the type of a member names its column, as written:
  `email: String @column("email_address")`, or on a single reference
  `writer: User @column("author_ref")`, where no `_id` is added. Without it the column of a reference is
  `<reference>_id`. The C# member is `Writer` (a `UserKey`) either way. A collection has no column, so an annotation there is a build
  error (`ORM036`), and so are two members that come to one column (`ORM013`), ignoring the case of ASCII letters as SQLite
  does.

When `@column` changes the name of a column of a member that a migration already recorded, `migration create` writes an
`alter` of the member, which renames the column and keeps its values.

A `unique` or a `check` in the `rules` block of an entity names a reference by its member name, such as
`unique(writer, title)`, and it stands for its column, whatever that is called.

On PostgreSQL the table is in the schema of its module: `"app"."user"`, or `"app"."recent_posts"`. On SQLite `@table("…")` is the
whole name of the table: `"recent_posts"`.

The schema can be named as well, as written: `module sales @schema("public");` for the tables of the module, and
`@table("tb_customers", schema: "legacy")` for one table. The C# namespace still comes from the module
name. See [existing databases](existing-databases.md#schemas). For a table that changes schema, `migration create`
writes an `alter` of the entity, which moves the table with its rows.

### Table Names On SQLite

SQLite has no schemas, so without `@table("…")` the schema of the module is part of the name of the table, before a dot:
`"app.user"`. A module name holds no dot, so the first one always separates the two, unless `@schema("…")` gave the module a
schema with a dot in it. SQL written by hand needs the quotes, or SQLite
reads `app.user` as the table `user` of a database called `app`:

```sql
SELECT * FROM "app.user";
```

SQLite ignores the case of ASCII letters in a name, quoted or not, so two entities whose names differ in that alone are one
table there: a build error (`ORM013`). So are two entities of different modules with the same `@table("…")` name, which
PostgreSQL would keep apart. A [schema that runs on PostgreSQL alone](#a-schema-that-runs-on-postgresql-alone) keeps them
apart too.

#### Databases Created By Earlier Versions

Earlier versions named the table `{module}_{entity}`, such as `app_user`, with the `@table("…")` name in the place of the entity, such
as `app_recent_posts`. Rename each table before the new version opens the database:

```sql
ALTER TABLE "app_user" RENAME TO "app.user";
ALTER TABLE "app_recent_posts" RENAME TO "recent_posts";
```

SQLite makes the foreign keys of the other tables follow the new name. Skipping this loses no data, but Goodb does not see
it: `EnsureCreated` creates an empty `"app.user"` beside `"app_user"`, and without it every statement fails with
`no such table`. PostgreSQL is not affected.

Adding `@table("…")` with the name an entity already had changes nothing on PostgreSQL. The migration that `create` writes
for it renames the table on SQLite, from `{module}.{entity}` to that name.

## Column Order

A statement names every column it reads or writes; none says `*`. The order is the one of the schema, whatever order the
table of the database has, so a table may hold its columns in any order and hold columns that the schema does not declare
(see [existing databases](existing-databases.md)). A whole entity (`select p`, `returning p`) is:

1. the value members, in the order of declaration;
2. then one column for each single reference, in the order of declaration (`<reference>_id`, or what
   `@column("…")` says). A collection has none.

Within each of the two, the members of the bases come before the entity's own, in the order `extending` lists them.

<!-- example:goql
entity User {
  id: Uuid @primary;
}
-->
```goql
abstract entity Audited {
  created_at: DateTime
  creator: User
}

entity Post extending Audited {
  id: Uuid @primary
  editor: User?
  title: String
}
```

The columns of `Post` are `created_at`, `id`, `title`, `creator_id`, `editor_id`.

The order of the *rows*, and of the elements of a collection, is another matter: nothing fixes it but `order by`.

## Column Types

`@postgres::column_type` gives a column another PostgreSQL type than that of its GoodbQL type. The C# type does not
change; Goodb writes the casts in the SQL. It goes on a member or on a `scalar`, and every member of that scalar takes it:

```goql
scalar Address extending String @postgres::column_type("inet")

entity Account {
  id: Uuid @primary @postgres::column_type("varchar(36)")
  email: String @unique @postgres::column_type("public.citext")
  address: Address?
}
```

The text is `name` or `schema.name`, either one followed by `(n)` or `(n, m)`. It is written into the SQL unquoted, so
`varchar`, `char` and `timestamptz` keep their meaning. Arrays are not supported.

**The type gives the column its default; `column_type` replaces it whole, size included, for every GoodbQL type.** The
column has to hold what the type promises: `String(120)` over `varchar(11)`, `Decimal(18, 2)` over `numeric(10, 2)`, or
`@max_length(200)` over `varchar(11)` is `ORM393`. A larger column is fine, and so is a type without a size over a sized
column.

| GoodbQL type | Column types |
| --- | --- |
| `String` | any |
| `Uuid` | `uuid`, `text`, `varchar`, `varchar(n)` with `n` of 36 or more, `char(36)` |
| `Byte`, `Short` | `smallint`, `integer`, `bigint`, `numeric` |
| `Int` | `integer`, `bigint`, `numeric` |
| `Long` | `bigint`, `numeric` |
| `Decimal` | `numeric`, `numeric(p, s)` |
| `Float` | `real`, `float8` |
| `Double` | `float8` |
| `Char` | `text`, `varchar`, `varchar(n)` |
| `Bool` | `boolean` |
| `DateTime` | `timestamptz` |
| `LocalDateTime` | `timestamp` |
| `Date` | `date` |
| `Time` | `time` |
| `Json` | `jsonb` |
| `JsonText` | `json` |
| `Bytes` | `bytea` |

The other names that PostgreSQL has for these (`int2`, `int4`, `int8`, `int`, `decimal`, `float4`, `bool`) are the same
types. `char(1)` is not there for `Char`: PostgreSQL reads a space kept in it as no character.

**`force: true`** takes a type outside of this table: `@postgres::column_type("text", force: true)`. It skips that check
alone, and the casts are written as usual. You answer for what the database then does. What was tried:

- A `Decimal` in `text`: it is written and read back, and compares and orders as a text, so that `10` comes before `9`.
- An `Int` in `smallint`: the values within the range of `smallint` work; a larger one is refused by PostgreSQL.
- A type of your own under an `Int`, such as `CREATE DOMAIN quantity AS integer CHECK (VALUE >= 0)`: it is written and
  read, and the domain refuses what its rule refuses.

A column of a reference takes the type of the key that it points to, part by part when the key is composite.

**What the database then does.** A comparison, an order, `min`, `max` and a `unique` are those of the column: `citext`
ignores case, `inet` orders by address, and an `enum` orders by the order of its values. A parameter is cast to the type of
the column (`$1::varchar(36)`), so that the index is used; the column is never cast to compare. A `String` parameter is
cast without the length (`$1::varchar`, `$1::bpchar`), because an explicit cast to `varchar(n)` would cut a longer value
without an error. A value that is read is cast back to the type of the member, and a text function (`contains`,
`upper`, `length`, `+`) reads the column as `text`. As text, an `inet` has its netmask (`10.0.0.1/32`), and a `char(n)`
loses its trailing spaces.

**A `Uuid` in a text column** is written in lower case. One that another program wrote in upper case is not found.

**The types have to exist.** Goodb creates none. [An extension that the schema declares](#extensions-of-postgresql) gives
its types: migrations activate it before the tables, and the type is named with the schema of the extension
(`@postgres::column_type("ext.citext")` with `postgres::extension citext @schema("ext")`). An `enum` is created before
the tables. Keep the schema of an extension on the `search_path`: a `unique` works from anywhere, but a statement does not
find the operators of a type elsewhere, and `citext` then compares as `text`.

SQLite has no such types: it keeps the column of the GoodbQL type, and `@sqlite::column_type` is not accepted.

**Migrations.** `migration create` writes `alter` for a change that can neither refuse nor lose a value: between the types
of the table of a `Uuid` (one that `force: true` adds is not one of them); for a `String`, to `text`, to `varchar`, or to a `varchar(n)` at least as long as the `varchar` or `char` it
was; and for a `Decimal`, to `numeric`, or to a `numeric(p, s)` with as many digits before the point and after it, or
more. Removing the annotation is an `alter` only where the column of the GoodbQL type holds every value of the one that
was: an `Int` comes back from `smallint`, and not from `bigint` or `numeric`. A size is changed the same way, and the size of a key is changed in the columns that refer to it. A smaller size, or
a first size on a column of none, is one of the others, also
under a `column_type` that keeps the column as it is, since SQLite holds the size. A longer `varchar`, `text`, `numeric`, and a `numeric(p, s)` with
the same `s` and a larger `p` do not write the table anew; another `s` does. Adding or removing `force` alone is no change. Any other is written with `declare`, and an `alter` of it is `ORM255`. The migration runs
`ALTER COLUMN … TYPE …` (with `USING` when the values have to be converted), and drops and adds again the foreign keys over the column, the policies that read it and
its default. Removing the annotation from a `Uuid` is what moves an existing table from text to `uuid`.

What `declare` runs is your SQL, so a default, a foreign key and an index in the way are yours to take off and put back.
A `declare` cannot change a column that a policy reads (`ORM243`): the same file takes the policy off and puts it back.
The tenant of this table goes from `text` to `inet`, whose old default PostgreSQL would not convert:

<!-- example:goml
create module app;

create session tenant: String;

create entity Note {
  id: Uuid @primary;
  tenant: String @default(session.tenant);

  rules {
    postgres::policy(tenant == session.tenant);
  }
}
-->
```goml
module app

alter entity Note { remove postgres::policy(tenant == session.tenant) }

declare {
  alter entity Note { alter tenant: String @postgres::column_type("inet") @default(session.tenant) }
}
run {
  postgres::sql {
    ALTER TABLE app.note ALTER COLUMN tenant DROP DEFAULT;
    ALTER TABLE app.note ALTER COLUMN tenant TYPE inet USING tenant::inet;
    ALTER TABLE app.note ALTER COLUMN tenant
      SET DEFAULT (NULLIF(current_setting('app.tenant', true), '')::text)::inet;
  }
}

alter entity Note { add postgres::policy(tenant == session.tenant) }
```

Taking the policy off needs `--allow-destructive`. Goodb does not notice a default that was not put back.

`apply`, `status` and `baseline` compare the size of an `external entity` with that of its table (`ORM436`): a smaller
column is refused.

Errors: `ORM390` no database before it, `ORM391` `@sqlite::column_type`, `ORM392` a text that is no type, `ORM393` a type
that does not keep the values of the member (a collection of values of such a `scalar` too), `ORM394` a member that says
another type than its `scalar`.

## The Databases Of A Project

A project with `.goql` files says which databases its schema runs on:

```xml
<PropertyGroup>
  <GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>   <!-- or one of the two; case is ignored -->
</PropertyGroup>
```

Without it the build stops with `ORM680`, which shows the line to paste. Another value is `ORM564`, and
`GoodbDatabase`, the former name, is `ORM681`. The build, `goodb-language-server` and `goodb` read it alike. It is never
taken from the packages the project refers to. A project without `.goql` files needs none.

With one database, the SQL of a unit is a constant of its method, and a session of the other database is refused. With
both, the SQL of each is in a generated file of its own.

## A Schema That Runs On PostgreSQL Alone

With `PostgreSql` as the one value:

- Two entities that are one table on SQLite alone are two tables, so `ORM013` is not told of them: two modules with the
  same `@table("…")` name, or names that differ only in the schema. Two modules may then give an index one name too.
- A [`check`](types-and-constraints.md#check-constraints), a policy and the `where:` of an index may compute `+ - * / %` and a sign over
  `Decimal`, and join texts with `+`, which the database gets as `||`. Arithmetic on a `Float` and `%` of a `Double`
  stay refused (`ORM132`): C# and PostgreSQL do not compute them alike.
- `ORM066` of `lower(…)` and `upper(…)` is not told, wherever they are written: a query, a mutation, a `view`, the body of
  a function, a migration.
- The generated code has no SQL of SQLite. A SQLite session refuses each unit and `GetAsync` of such a schema, and
  `GoodbSqlite.EnsureCreatedAsync` refuses the whole schema before any statement, each naming `GoodbDatabases`.
- `goodb migration apply`, `status`, `baseline`, `mark` and `script` refuse SQLite, when the project says so or when the
  migrations declare what only PostgreSQL holds. `create` asks for nothing of SQLite.
- A project this one refers to keeps its own setting. An application of both kinds opens a SQLite session and runs the
  units of the libraries that hold there; those of this project throw, and `EnsureCreatedAsync` refuses as above. An
  application whose migrations hold the tables of a library of PostgreSQL alone says the property too.

The migrations written before the property replay to the same text and `migrations.lock`. Adding `Sqlite` brings the
errors back, in the schema and in the migrations.

## A Schema That Runs On SQLite Alone

With `Sqlite` as the one value, a column may have the name of a system column of PostgreSQL (`ORM116` is not told), and
two tables that only PostgreSQL would take for one are two. The names that `ORM032` compares are those of SQLite: one set
for tables and indexes, compared whole, and the constraints of each table. So two tables may each have a `unique` of one
name, and an index may have the name of a constraint. The generated code has no SQL of PostgreSQL, whose sessions are
refused, and so are the `goodb migration` commands over PostgreSQL.

The limits of PostgreSQL are not told either:

- The 63 bytes that it keeps of a name: two columns of one entity may differ after them (`ORM013`), and the names of a
  database function (`ORM370`), a foreign key (`ORM625`), an extension (`ORM386`) and a role (`ORM520`) may be longer.
- What it asks of the names of policies (`ORM359`, `ORM522`). SQLite has none.
- A `JsonText` member may be in an index (`ORM508`).
- A module or a table may be in the database schema `goodb`. The history of migrations is the table
  `goodb_migration_history` on SQLite.

Adding `PostgreSql` later brings these errors back, in the schema and in the migrations. The `goodb` command reads the
databases from the project in the current folder. Without one, it takes a command for a SQLite database as one of SQLite
alone, and every other command tells the limits.

These are rules of the language, and hold for every project:

- Two constraints of one table differ in the first 63 bytes of their names (`ORM032`): a migration finds a constraint
  by them on either database. A generated name is cut there with a hash, so that it is the same everywhere.
- A key has 32 columns at most (`ORM165`).
- What is written for PostgreSQL has to be well formed: `to:` names a role, and never `"public"` or `"none"` (`ORM520`),
  and an entity with a policy for a role has one for every role too (`ORM521`).

## External Entities

`external entity` maps a table that this project does not own: that of another project over the same database, whose owner
declares it `entity`, or of nobody here.

```goql
module platform

@table("operators")
external entity Operator {
  id: Uuid @primary
  name: String
}
```

- It is queried and written as any entity, and a reference to it makes a foreign key.
- It is never created, altered or dropped: not by `EnsureCreated`, not by a migration.
- Declare only the members you need. An `insert` that leaves out a required column of the table is refused by the database,
  not by the build.
- `external` stands before `entity`, after the annotations. It does not go with `abstract entity` or `trait` (`ORM430`), and
  nothing extends an external entity (`ORM431`).
- It takes no `postgres::policy`, its own or inherited (`ORM433`): row level security of the table is its owner's.
- It takes no index, its own or inherited (`ORM551`), whether written `@index` or `@postgres::index` after a member or
  `index` or `postgres::index` in `rules`: Goodb makes nothing in its table. It takes a partial `unique(…, where: …)` in
  `rules`, which says that the table has that unique index: `matched by` may name it, and `apply` does not look for it.
- One project may not declare an entity of one name both ways (`ORM432`).
- It maps a table. For a view of the database write `external view`: `apply`, `status` and `baseline` refuse an
  `external entity` that is one (`ORM436`).
- See [migrations](migrations.md#external-entities) for what `apply` looks for in the database.

### External Views

`external view` maps a view that this project does not make. It declares the columns that are read, and is read as any other
[view](queries.md#views):

```goql
module sales

entity Shop {
  id: Uuid @primary
  name: String
}

@table("shop_revenue")
external view ShopRevenue {
  shop: Shop
  total: Decimal @column("sum")
}

query shop_revenue_by_shop(shop: Uuid) {
  from r in ShopRevenue where r.shop.id == shop select r
}
```

- `EnsureCreated` and the migrations never make, change or drop it. `apply`, `status` and `baseline`
  [look for it](migrations.md#external-views). A materialized view of PostgreSQL is one too, and what makes it
  refreshes it (`ORM697`).
- It is never written to, and nothing refers to it (`ORM689`).
- Its members take `@column` and `@postgres::column_type`. It has no key, so no `GetAsync`, no `rules`, no collection of entities, and it extends
  nothing (`ORM688`).
- **Goodb does not know what it reads.** A unit over it is not compared with the values of the session, and no role is refused for a
  policy of a table under it. On PostgreSQL the policies hold for who reads only when the view that
  reads the table has `security_invoker` and none on the way is materialized; `goodb migration status` warns of the others.

## Functions Of The Database

A schema declares a function that the database has, at the level of a module, and every file of the module can
[call it](advanced-units.md#functions-of-the-database):

```goql
module app

function unaccent(value: String): String = "public.unaccent"
function similarity(left: String, right: String?): Double? = postgres::"public.similarity", sqlite::"similarity"
```

The text is the name in the database, `name` or `schema.name`, with its case. Each part is written **quoted, as an
identifier**: nothing of it is SQL.

- A parameter is a value type, with `?` where it takes null, or a `Set`, `List`, `Bag` or `Map` of values. The result is a
  value type, with `?` when it may be null. Neither is a `scalar` (`ORM370`): write the type that it extends, which takes the
  values of the scalar as they are. **The build believes the declaration**: it cannot ask the database. A result
  declared without `?` that is null fails when the row is read.
- Without a type, as `function lock_key(key: Long) = "lock_key"`, the function gives nothing, and a mutation
  [calls it as a statement](mutations.md#calling-a-function-that-gives-nothing).
- On PostgreSQL an argument that is not a parameter is cast to the declared type. Declare the type that the column has: over
  one that differs, such as `citext` declared as `String`, the value is converted before the call.
- One name without a database serves both. SQLite has no schemas, so `"schema.name"` is a name for PostgreSQL alone.
- `postgres::"…", sqlite::"…"` gives a name for each database named. A unit that calls a function with no name for the
  database of its session throws `NotSupportedException` before any statement runs.
- A function cannot take the name of another function, `alias` or unit of its module (`ORM371`), and no row, `let`, lambda
  or parameter of the module's units can take its name.

Some names that look like functions are syntax of PostgreSQL alone, and a quoted name is never one of them. A declaration
that gives one to PostgreSQL, without a schema or in `pg_catalog`, is `ORM370`, which says what to write:

| Name | In GoodbQL |
| --- | --- |
| `coalesce` | `a ?? b` |
| `greatest`, `least` | `a > b ? a : b`, `a < b ? a : b`. They differ where one is missing: PostgreSQL gives the other one. |
| `nullif` | `a == b ? null : a` |
| `trim` | The function `postgres::"btrim"`, which takes spaces off, or `trim(a)`, which takes off every white space |
| `cast` | `a as Type` |
| `current_timestamp`, `localtimestamp`, `current_date` | `now()`, `now() in zone tz`, `(now() in zone tz).date` |
| `current_role`, `user`, `current_catalog` | the functions `postgres::"current_user"` and `postgres::"current_database"` |
| `current_time`, `localtime`, `grouping`, `merge_action`, `treat`, and the `xml…` and `json_…` forms | nothing |

`extract`, `json_object`, `normalize`, `overlay`, `position`, `substring` and `xmlexists` are functions too, called with
commas and no words: `position` is `"position"(text, part)`. A function of your own may have any name, with its schema:
`postgres::"public.coalesce"`. SQLite has functions of some of these names, so `sqlite::"coalesce"` is taken, and so is
`"coalesce"` in a project of SQLite alone. For one that SQLite does not have, as `sqlite::"greatest"`, your program
[registers the function](#on-sqlite). A migration that was written before still reads such a name.

A function with a body in braces is no function of the database: it is
[written in GoodbQL](advanced-units.md#functions-with-a-body), and the database never has it.

### A Pure Function

Goodb takes every function of the database for one that may give another value at each call, as `gen_random_uuid` does. Most
are not like that, and `@pure` says so:

```goql
module app

@pure
function tax(amount: Int): Int = "tax"
```

**In one statement, two calls with the same arguments give the same result, and a call changes nothing.** A function that
reads a table or a setting may be `@pure`. One that writes, takes a lock, or reads a sequence, a random number or the running
clock is not. The build believes the annotation, as it believes the types.

Goodb then writes the call where its value is read, and the database can search an index: a
[named query](shapes-joins-and-subqueries.md#before-from) that is read twice, a `let` of a view, and an
[argument](advanced-units.md#functions-with-a-body) that a body reads twice are no longer computed apart, and `returning` of a plain
`insert … else keep` accepts the call. A `let` of a query is still one call.

- It stands before `function`, for every name of the declaration. Anywhere else it is `ORM036`. A function with a body is as pure
  as what it calls, and a function of the language needs none.
- On PostgreSQL the function has to be `STABLE` or `IMMUTABLE`. **A `CREATE FUNCTION` that says nothing is `VOLATILE`**: the
  database then searches no index in a join, and what such a function reads from a table may change between two calls.
  `goodb migration status`, and `apply --project`, warn of it with the `ALTER FUNCTION … STABLE` to run.
- On SQLite, register it with `isDeterministic: true`, and any other function without it. Without it the results are the same, with
  more calls.
- It promises no index over the function, which needs `IMMUTABLE`, and a `check` and a policy still call none (`ORM374`).

### Column Types Of A Function

On PostgreSQL an argument that is not a parameter is cast to the declared type, so a `daterange` column of a `String`
member would reach `upper_inf` as `text`, which has no such function. A parameter and the result take
[`@postgres::column_type`](#column-types), after the type and its `?`:

```goql
function is_open(period: String @postgres::column_type("daterange")): Bool = postgres::"pg_catalog.upper_inf"
function hull(one: String @postgres::column_type("daterange"), other: String @postgres::column_type("daterange")):
  String @postgres::column_type("daterange") = postgres::"pg_catalog.range_merge"
```

- The rules are those of a member: only a `String` or a `Uuid`, and `ORM390` to `ORM393`. Any other annotation is
  `ORM036`, and a collection takes no column type.
- A column of that very type is passed as it is. Everything else is cast to the type: a column of another type, a
  `String` column, a C# parameter, a session value, a literal and what is computed. A text type is cast to without its
  length, so nothing is cut.
- A result with a column type is a value of that type, as a column of it: it is read as the GoodbQL type, a value that is
  compared with it is cast to the type, and it goes to another function of the same type as it is.
- On SQLite the annotation changes nothing. [`migration status`](migrations.md#functions-that-are-missing) asks for the
  function with these types; it does not ask what it returns.

### Creating The Function

Goodb does not create the function and does not compare it. A function of an extension comes with the
[extension](#extensions-of-postgresql), which the schema declares:

```goql
module app

postgres::extension unaccent @schema("public")

function unaccent(value: String): String = "public.unaccent"
```

One that no extension brings is created by a migration, in a `sql` block of [`migration create`](migrations.md)'s file or of
one written by hand:

```goml
postgres::sql {
  CREATE FUNCTION public.initials(value text) RETURNS text LANGUAGE sql IMMUTABLE AS $$ SELECT left(value, 1) $$;
}
```

A function that is not there is an error of the database, and the exception of the provider reaches the caller as it is.
[`migration status`](migrations.md#functions-that-are-missing) says which declared functions the database does not have.

## Extensions Of PostgreSQL

A schema declares the extensions that its database needs, at the level of a module:

```goql
module app

postgres::extension unaccent @schema("public")
postgres::extension "uuid-ossp"
```

- The name is quoted when it is no identifier. Without `@schema` the schema is `public`. The name and the schema are
  identifiers, always written quoted in SQL: nothing of them is SQL.
- An extension belongs to the database, not to the module. Declared twice with one schema it is one; with two schemas the
  build fails and names both places (`ORM387`).
- The database is written: without `postgres::`, or with `sqlite::`, the build fails (`ORM385`). SQLite passes over
  extensions.
- `extension` is not a reserved word: a member may have that name.
- No version is declared, and nothing is created with `CASCADE`: declare what an extension requires, before it.
- Types of extensions cannot be columns.

[Migrations](migrations.md#extensions) activate them, and so does `GoodbPostgres.EnsureCreatedAsync`, which throws
`InvalidOperationException` where `apply` refuses.

### On SQLite

SQLite has no stored functions: the program registers each one on every connection that Goodb opens.

```csharp
var sessions = GoodbSqlite.CreateSessionFactory(
    connectionString,
    new SqliteOptions
    {
        ConfigureConnection = connection =>
            connection.CreateFunction("unaccent", (string value) => Unaccent(value), isDeterministic: true),
    }
);
```

The name is the one declared for SQLite, without quotes. The function receives and returns values as SQLite stores them:
whole numbers and `Bool` as integers (0 or 1), `Float` and `Double` as reals, and `Decimal`, `Uuid`, dates, times and JSON
as texts. A collection parameter arrives as the text of a JSON array, or of a JSON object for a `Map`. Give the C#
parameter a nullable type where the declaration has `?`.
