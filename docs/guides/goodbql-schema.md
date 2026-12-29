# GoodbQL Schema Guide

GoodbQL schema files use the `.goql` extension. They describe modules, entities, scalar members, references, relationship collections, primary keys, and concurrency members.

## Comments

`#` and `//` each begin a comment that runs to the end of the line, and `/*` begins one that runs to the next `*/`, as
in C#: it may span lines, and it does not nest. A comment may stand wherever a space may, in schemas, queries and
mutations. Inside a text these marks are part of the text, so `@default("https://example.com/#top")` keeps both. A `/*`
that is not closed is an error. There is no other comment: `--` is two minus signs.

```goql
# A comment on a line of its own.
entity Link {            // after a brace
  id: Uuid @primary;     # after a member
  url: String;
  /* A comment
     over two lines. */
}
```

## Line Ends In A Text

A text in quotes may go over several lines, and it keeps the line ends of the file. A checkout of Git that changes `CRLF`
into `LF`, or the other way, then changes the text of a check, of a policy or of a value without anybody writing it. A text
that has a `CRLF` written in the file is a warning, `ORM530`, once for each text, in schemas, queries, mutations and
migrations. Line ends outside a text and the escape `\r` of a query or mutation give none, and neither does the body of a
`sql` block of a migration, which Goodb does not read. Keep the files as `LF`:

```
*.goql text eol=lf
*.goml text eol=lf
```

`migration create` takes `CRLF` and `LF` for the same text, as the hash of `migrations.lock` does, and writes `LF`.

## Module

```goql
module app;
```

A module maps to a database schema and contributes to the generated namespace. With a root namespace and schema folder, generated code uses a PascalCase namespace path.

### Same Names In Several Modules

Two modules may declare entities of the same name. A name then means the entity of the module that uses it:

- A query, a mutation and each of its `with` bindings read the entity of their file's `module`.
- A file declares its module first (`ORM095`).
- A reference, `extending`, the type of a parameter and the entity of a unit all follow one rule, below.

### Names Across Files And Modules

No file is ever named. A name of an entity, a trait, an abstract entity, a scalar or an alias is looked for:

1. in the module of the file, over all its files;
2. otherwise in the whole project, where only one declaration may have it.

When more than one declaration outside of the module has the name, the build fails (`ORM043`): write `module.Name`, which
means that declaration and no other. `module.Name` is read wherever such a name is: the type of a member, the element of a
collection, `extending`, `alias Name = module.Type;`, the type of a parameter, `from x in module.Entity`, `join`,
`insert`, `update` and `delete`.

```goql
module academic;

entity Menu {
  id: Uuid @primary;
  class_group: ClassGroup;        # an entity of another file, found by its name
  operator: platform.Operator;    # the module is written only where it says more
}
```

In `from x in c.orders`, `c` is the alias of a row before it is a module. A unit with an alias of the name of a module that
it also writes as a module is `ORM434`: rename the alias. A function has no lookup over the project: one of another module
is always written `module.name(…)`.

References between modules make foreign keys between their schemas on PostgreSQL; on SQLite the tables are
`"module.table"`. Modules may refer to each other.

## External Entities

`external entity` maps a table that this project does not own: that of another project over the same database, whose owner
declares it `entity`, or of nobody here.

```goql
module platform;

@table("operators")
external entity Operator {
  id: Uuid @primary;
  name: String;
}
```

- It is queried and written as any entity, and a reference to it makes a foreign key.
- It is never created, altered or dropped: not by `EnsureCreated`, not by a migration.
- Declare only the members you need. An `insert` that leaves out a required column of the table is refused by the database,
  not by the build.
- `external` stands before `entity`, after the annotations. It does not go with `abstract entity` or `trait` (`ORM430`), and
  nothing extends an external entity (`ORM431`).
- It takes no `@postgres::policy`, its own or inherited (`ORM433`): row level security of the table is its owner's.
- It takes no `@index` and no `@postgres::index`, its own or inherited (`ORM551`): Goodb makes nothing in its table. It
  takes a partial `@unique(…, where: …)`, which says that the table has that unique index: `matched by` may name it, and
  `apply` does not look for it.
- One project may not declare an entity of one name both ways (`ORM432`).
- See [migrations](migrations.md#external-entities) for what `apply` looks for in the database.

## Entity

A module declares an entity once, over all its files (`ORM013`); an `abstract entity` is the exception, since every file
that extends it declares it, as it does a `trait`.

An `abstract entity` has no table, so no reference or collection targets one (`ORM096`).

```goql
entity User {
  id: Uuid @primary;
  email: String @unique;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  version: Int @concurrency;
}
```

Entity names are PascalCase. Member names are snake_case in GoodbQL and become PascalCase members in generated C#.

## Names For Types And Shared Members

| | What it is | Has rules | |
| --- | --- | --- | --- |
| `alias` | another name for a type, a collection included | no | `alias Titles = Map<String, Title>;` |
| `scalar` | a value with constraints | yes | `scalar Locale extending String @max_length(5);` |
| `trait` | members that entities reuse | those of the members | `trait Audited { created_at: DateTime; }` |
| `abstract entity` | an entity that others inherit from, a table for each concrete entity | those of the members | `abstract entity Party { … }` |

An **alias** is gone after the build reads it: the C#, the SQL and the migrations are those of the type that it names. It
may name a value type, a `scalar`, an entity, a collection with its type arguments or another alias, may be declared after
its use and in any file of its module, and serves members, collections, the base of a scalar, `extending`, parameters and
the entity of a unit. It takes no annotation (a type with rules is a `scalar`) and no `?`, which stands where a member is
declared. An alias of nothing is `ORM320`, one of itself `ORM321`, an optional one `ORM322`, and a name that something
else has `ORM323`.

```goql
alias Money = Decimal;

entity Invoice {
  id: Uuid @primary;
  total: Money;
  discount: Money?;
}
```

A **scalar** is a type of its own name with rules that every member of it gets:

```goql
scalar Locale extending String @max_length(5);

entity Title {
  id: Uuid @primary;
  locale: Locale;
}
```

A unit declares a parameter with the name of a scalar too (`locale: Locale`, `optional locale: Locale`,
`locales: List<Locale>`), of the C# type of its base, or of [a type of yours](#types-of-your-own-in-c). A parameter checks
no constraint of the scalar: the database checks what is written, and a value that no row can hold matches none. Where the
files of a module declare one scalar over two bases, it is no parameter type (`ORM001`). A `Set`, `Bag` or `Map`
parameter takes the value types only, not a scalar. A scalar has no name of a type of the language or of an entity of its
module (`ORM323`).

A **trait** is members that entities, abstract entities and other traits take with `extending`, as many as they like. It
has no table and no C# type or interface, is not queried and is no type of a member (`ORM324`). It takes what an
`abstract entity` takes, `@unique(…)` and `@check(…)` in front of it included, and is declared before what extends it, in
the same file. A trait reached by two ways counts once; two members of one name from two places are `ORM034`; a trait
extends traits alone.

```goql
trait Audited {
  created_at: DateTime;
  updated_at: DateTime?;
}

abstract entity Party {
  id: Uuid @primary;
  name: String;
}

entity Person extending Party, Audited {
  birth: Date;
}
```

An **abstract entity** says that each entity that extends it *is* one of it, with a table of its own for each:

```goql
abstract entity Party {
  id: Uuid @primary;
  name: String;
}

entity Company extending Party {
  tax_number: String;
}
```

## Annotations

An annotation is `@name` or `@name(arguments)`. It has one place:

- What declares **one thing** in a line takes its annotations **after** its type or name, and always ends in `;`:
  `module sales @schema("vendas");`, `scalar Money extending Decimal @min(0);`, `name: String @max_length(120);`.
- An `entity`, an `abstract entity` and a `trait` take them **in front**.

A member with several may continue on the lines below, indented under it:

```goql
entity Customer {
  id: Long @primary;
  code: String @unique
    @column("customer_code")
    @regex("^[A-Z]{3}[0-9]+$");
}
```

```goql
scalar Money extending Decimal @min(0);

@table("tb_invoices")
@unique(customer, number)
@check(issued_at <= due_at, name: "invoice_dates")
entity Invoice {
  id: Long @primary;
  number: Int;
  issued_at: Date;
  due_at: Date;
  customer: Customer @column("customer_ref");
  total: Money;
}

@primary(invoice, position)
entity InvoiceLine { invoice: Invoice; position: Int; description: String; }
```

| Annotation | On | Says |
| --- | --- | --- |
| `@primary` | a member or scalar; an entity, with members | Primary key |
| `@concurrency` | a member or scalar | Optimistic concurrency token, counted by Goodb |
| `@generated` | a member | The database fills the key |
| `@default(value)` | a member | What an insert writes when the member is left out |
| `@unique` | a member or scalar; an entity, with members | No two rows alike; with `where:`, a [partial unique index](#partial-unique-indexes) |
| `@index` | a member; an entity, with members | An [index](#indexes) |
| `@check(expression)` | a member, scalar or entity | A condition each row meets ([or SQL](#checks-written-in-sql)) |
| `@one_of(a, b, …)` | a member or scalar | One of these values |
| `@min(n)`, `@max(n)`, `@range(min, max)` | a member or scalar | Bounds, included; a `range` whose least is over its most is `ORM118` |
| `@min_exclusive(n)`, `@max_exclusive(n)` | a member or scalar | Bounds, left out |
| `@min_length(n)`, `@max_length(n)`, `@length(n)` | a member or scalar | Length: characters of a `String`, bytes of a `Bytes` |
| `@length(min, max)` | a member or scalar | Both bounds of the length, as one constraint; a least over the most is `ORM118` |
| `@regex("…")` | a member or scalar | A pattern (PostgreSQL) |
| `@column("…")` | a member or a to-one reference | The name of its column |
| `@table("…")`, `@table("…", schema: "…")`, `@table(schema: "…")` | an entity | The name of its table and schema |
| `@schema("…")` | `module` | The database schema of its tables |

- On a member or a scalar, an annotation is about it and names no member. On an entity, `@primary`, `@unique` and
  `@check` say which members. Those names are identifiers, and each is checked (`ORM031`).
- `@length(1, 4096)` is one constraint, `CHECK (length(x) >= 1 AND length(x) <= 4096)`, with one name, as a table that
  exists often has it (`octet_length` for `Bytes`). `@min_length(1) @max_length(4096)` are two. The least length above the
  most is an error (`ORM118`).
- Every constraint takes `name: "…"`, the name of the constraint in the database. Named arguments come last.
- Constraints and `@column` of an abstract entity and of a trait are inherited, and so are the constraints of a custom
  scalar. `@table` is not: neither has a table.
- A composite primary key may name required references, along with other members. A reference to such an entity has
  [one column for each part](#references-to-a-composite-key). A key of one reference is not supported.
- Only `@check`, `@index`, and `@unique` over an entity, may be written twice on one declaration.
- A `query`, a `mutation` and a `group` have no annotation yet.

Errors: `ORM036` an annotation where it has no meaning (one after the name of an entity or a trait included), `ORM106` an unknown one, `ORM107` a repeated one, `ORM108` one
with nothing after it, `ORM109` wrong arguments.

### One Database Only

`database::thing` exists in that database only, as `std::now()` belongs to `std`; the databases are `postgres` and
`sqlite`, and neither word is reserved. An annotation may be written `@postgres::name(…)` only when it changes the
database without changing the C# or the meaning of the model, so `@primary`, `@generated`, `@default`, `@concurrency` and
`@unique` never may. Four annotations take a database: [`@check`](#checks-written-in-sql), as `@postgres::check` or
`@sqlite::check`, [`@postgres::index`](#what-only-postgresql-has), which creates nothing on SQLite,
[`@postgres::column_type`](#column-types) and [`@postgres::policy`](multi-tenancy.md); SQLite refuses
the last two (`ORM391`, `ORM358`). A prefix on any other is `ORM381`, an unknown database `ORM380`, and an unknown annotation behind a prefix `ORM382`. In a migration, `postgres::sql { … }` and `sqlite::sql { … }` are SQL for one
database ([migrations](migrations.md#sql-blocks)).

### Texts In An Annotation

A text in a schema goes to the database as it is written. The only escape is `\"`: a backslash followed by anything else
is a backslash and that character, so `@default("a\nb")` holds the four characters `a`, `\`, `n`, `b`. A unit is
different and reads `\"`, `\\`, `\n`, `\r` and `\t` ([queries and mutations](queries-and-mutations.md)).

A schema does not decode them because its texts are the definition of the database. `@regex` and `@check` carry patterns
whose backslashes mean something to the database, one rule holds for every text of a schema, so that a `@check` and a
`@default` say the same value with the same text, and decoding would silently change the columns and constraints of an
existing database. To put a line break in a value, write it as a line break inside the quotes. A line that ends in
`CR LF` puts both characters in the value.

### From The Earlier Syntax

Earlier versions wrote constraints and database names in blocks, after names and, later, as annotations in front of a
member, a scalar or a module. Those forms no longer build: each is one `ORM105` that shows the new text. So are
`@order_by` and `@key`, which are options of their collection now. To rewrite files
(`.goql`, GoodbQL in C# strings, and Markdown code blocks), run from a
checkout of this repository:

```bash
dotnet run --file tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
```

It keeps comments and blank lines, and lists what it could not convert. It also rewrites `.goml` files, and says so when
the hash of a migration changed; `goodb migration lock` then writes the hash to the lock. A converted file is left as it
is.

| Earlier | Now |
| --- | --- |
| `@primary id: Uuid;` | `id: Uuid @primary;` |
| `@max_length(3) scalar Code extending String;` | `scalar Code extending String @max_length(3);` |
| `@schema("public") module sales;` | `module sales @schema("public");` |
| `id: Uuid { constraint primary; }` | `id: Uuid @primary;` |
| `name: String { constraint unique as user_name; }` | `name: String @unique(name: "user_name");` |
| `age: Int { constraint range(min = 0, max = 130); }` | `age: Int @range(0, 130);` |
| `email: String { annotation column("mail"); }` | `email: String @column("mail");` |
| `scalar Code extending String { constraint max_length(3); }` | `scalar Code extending String @max_length(3);` |
| `entity E { … constraint unique on (a, b); }` | `@unique(a, b) entity E { … }` |
| `entity E { … constraint check (a < b) as ordered; }` | `@check(a < b, name: "ordered") entity E { … }` |
| `entity E db("legacy", "tb_e") { … }` | `@table("tb_e", schema: "legacy") entity E { … }` |
| `@order_by(a, b desc) lines: List<Line>;` | `lines: List<Line>(order: [a, b desc]);` |
| `@key(code) prices: Map<String, Price>;` | `prices: Map<String, Price>(key: code);` |
| `module sales db("public");` | `module sales @schema("public");` |

## Database Names

A module is a database schema, an entity a table and a member a column. The names are the `snake_case` of the GoodbQL ones
(see [naming](naming-and-generated-code.md)).

- `@table("…")` before an entity names its table, as written: `@table("recent_posts") entity RecentPost { … }`.
- `@column("…")` after the type of a member names its column, as written:
  `email: String @column("email_address");`, or on a single reference
  `writer: User @column("author_ref");`, where no `_id` is added. Without it the column of a reference is
  `<reference>_id`. The C# member is `WriterId` either way. A collection has no column, so an annotation there is a build
  error (`ORM036`), and so are two members that come to one column (`ORM013`), ignoring the case of ASCII letters as SQLite
  does.

When `@column` changes the name of a column of a member that a migration already recorded, `migration create` writes an
`alter` of the member, which renames the column and keeps its values.

A `@unique(…)` or `@check(…)` of an entity names a reference by its member name, such as
`@unique(writer, title)`, and it stands for its column, whatever that is called.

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

## A Schema That Runs On PostgreSQL Alone

Some rules exist because a schema has to run on SQLite too. A project that never opens SQLite can say so:

```xml
<PropertyGroup>
  <GoodbDatabase>PostgreSql</GoodbDatabase>   <!-- the one value, ignoring case -->
</PropertyGroup>
```

Another value is `ORM564`. It is read by the build, `goodb-language-server` and `goodb`. It is never taken from the
packages the project refers to: without the property the schema runs on both.

With it:

- Two entities that are one table on SQLite alone are two tables, so `ORM013` is not told of them: two modules with the
  same `@table("…")` name, or names that differ only in the schema. Two modules may then give an index one name too.
- A [`check`](#check-constraints), a policy and the `where:` of an index may compute `+ - * / %` and a sign over
  `Decimal`, and join texts with `+`, which the database gets as `||`. Arithmetic on a `Float` and `%` of a `Double`
  stay refused (`ORM132`): C# and PostgreSQL do not compute them alike.
- `ORM066` of `ToLower()` and `ToUpper()` is not told.
- The generated code has no SQL of SQLite. A SQLite session refuses each unit and `GetAsync` of such a schema, and
  `GoodbSqlite.EnsureCreatedAsync` refuses the whole schema before any statement, each naming `GoodbDatabase`.
- `goodb migration apply`, `status`, `baseline`, `mark` and `script` refuse SQLite, when the project says so or when the
  migrations declare what only PostgreSQL holds. `create` asks for nothing of SQLite.
- A project this one refers to keeps its own setting. An application of both kinds opens a SQLite session and runs the
  units of the libraries that hold there; those of this project throw, and `EnsureCreatedAsync` refuses as above. An
  application whose migrations hold the tables of a library of PostgreSQL alone says the property too.

The migrations written before the property replay to the same text and `migrations.lock`. Taking the property away brings
the errors back, in the schema and in the migrations.

## Column Order

A statement names every column it reads or writes; none says `*`. The order is the one of the schema, whatever order the
table of the database has, so a table may hold its columns in any order and hold columns that the schema does not declare
(see [existing databases](existing-databases.md)). A whole entity (`select p`, `returning p`) is:

1. the value members, in the order of declaration;
2. then one column for each single reference, in the order of declaration (`<reference>_id`, or what
   `@column("…")` says). A collection has none.

Within each of the two, the members of the bases come before the entity's own, in the order `extending` lists them.

```goql
abstract entity Audited {
  created_at: DateTime;
  creator: User;
}

entity Post extending Audited {
  id: Uuid @primary;
  editor: User?;
  title: String;
}
```

The columns of `Post` are `created_at`, `id`, `title`, `creator_id`, `editor_id`.

The order of the *rows*, and of the elements of a collection, is another matter: nothing fixes it but `order by`.

## Member Syntax

A member is a name, a type and, optionally, annotations:

```goql
entity Account {
  id: Uuid @primary;
  email: String @unique @max_length(200);
  nickname: String?;
}
```

A member is required unless `?` follows its type. A required value is `required` in C#; an optional one is nullable.

## Value Types

| GoodbQL | C# |
| --- | --- |
| `String` | `string` |
| `Char` | `char` |
| `Byte`, `Short`, `Int`, `Long` | `byte`, `short`, `int`, `long` |
| `Bytes` | `byte[]` |
| `Float`, `Double` | `float`, `double` |
| `Decimal` | `decimal` |
| `Bool` | `bool` |
| `Uuid` | `Guid` |
| `DateTime`, `LocalDateTime` | `DateTime` |
| `Date` | `DateOnly` |
| `Time` | `TimeOnly` |
| `Json`, `JsonText` | `string` |

The names are case sensitive: `string`, `uuid` or `int` is an unknown type (`ORM003`).

## Column Types

`@postgres::column_type` gives a column another PostgreSQL type than that of its GoodbQL type. The C# type does not
change; Goodb writes the casts in the SQL. It goes on a member or on a `scalar`, and every member of that scalar takes it:

```goql
scalar Address extending String @postgres::column_type("inet");

entity Account {
  id: Uuid @primary @postgres::column_type("varchar(36)");
  email: String @unique @postgres::column_type("public.citext");
  address: Address?;
}
```

The text is `name` or `schema.name`, either one followed by `(n)` or `(n, m)`. It is written into the SQL unquoted, so
`varchar`, `char` and `timestamptz` keep their meaning. Arrays are not supported.

| GoodbQL type | Column types it takes |
| --- | --- |
| `String` | any |
| `Uuid` | `uuid`, `text`, `varchar`, `varchar(n)` with `n` of 36 or more, `char(36)` |
| any other | none |

A column of a reference takes the type of the key that it points to, part by part when the key is composite.

**What the database then does.** A comparison, an order, `Min`, `Max` and a `unique` are those of the column: `citext`
ignores case, `inet` orders by address, and an `enum` orders by the order of its values. A parameter is cast to the type of
the column (`$1::varchar(36)`), so that the index is used; the column is never cast to compare. A `String` parameter is
cast without the length (`$1::varchar`, `$1::bpchar`), because an explicit cast to `varchar(n)` would cut a longer value
without an error. A value that is read is cast back to the type of the member, and a text function (`Contains`,
`ToUpper`, `Length`, `+`) reads the column as `text`. As text, an `inet` has its netmask (`10.0.0.1/32`), and a `char(n)`
loses its trailing spaces.

**A `Uuid` in a text column** is written in lower case. One that another program wrote in upper case is not found.

**The types have to exist.** Goodb creates none. [An extension that the schema declares](#extensions-of-postgresql) gives
its types: migrations activate it before the tables, and the type is named with the schema of the extension
(`@postgres::column_type("ext.citext")` with `postgres::extension citext @schema("ext");`). An `enum` is created before
the tables. Keep the schema of an extension on the `search_path`: a `unique` works from anywhere, but a statement does not
find the operators of a type elsewhere, and `citext` then compares as `text`.

SQLite has no such types: it keeps the column of the GoodbQL type, and `@sqlite::column_type` is not accepted.

**Migrations.** `migration create` writes `alter` for a change that can neither refuse nor lose a value: between the types
of a `Uuid`; and for a `String`, to `text`, to `varchar`, or to a `varchar(n)` at least as long as the `varchar` or `char`
it was. Any other is written with `declare`, and an `alter` of it is `ORM255`. The migration runs
`ALTER COLUMN … TYPE … USING …`, and drops and adds again the foreign keys over the column, the policies that read it and
its default. Removing the annotation from a `Uuid` is what moves an existing table from text to `uuid`.

What `declare` runs is your SQL, so a default, a foreign key and an index in the way are yours to take off and put back.
A `declare` cannot change a column that a policy reads (`ORM243`): the same file takes the policy off and puts it back.
The tenant of this table goes from `text` to `inet`, whose old default PostgreSQL would not convert:

```goml
module app;

alter entity Note { remove @postgres::policy(tenant == session::tenant); }

declare {
  alter entity Note { alter tenant: String @postgres::column_type("inet") @default(session::tenant); }
}
run {
  postgres::sql {
    ALTER TABLE app.note ALTER COLUMN tenant DROP DEFAULT;
    ALTER TABLE app.note ALTER COLUMN tenant TYPE inet USING tenant::inet;
    ALTER TABLE app.note ALTER COLUMN tenant
      SET DEFAULT (NULLIF(current_setting('app.tenant', true), '')::text)::inet;
  }
}

alter entity Note { add @postgres::policy(tenant == session::tenant); }
```

Taking the policy off needs `--allow-destructive`. Goodb does not notice a default that was not put back.

Errors: `ORM390` no database before it, `ORM391` `@sqlite::column_type`, `ORM392` a text that is no type, `ORM393` a type
that does not keep the values of the member (a collection of values of such a `scalar` too), `ORM394` a member that says
another type than its `scalar`.

## Types Of Your Own In C#

A `scalar` may name a C# type of yours. The generated code then has that type wherever it had the type of the base. The
database does not change: the column, its constraints and the migrations are those of the base.

```goodbql
scalar Email extending String @csharp("Domain.Email", converter: "App.Persistence.EmailConverter");
scalar State extending String @one_of("open", "closed") @csharp("Domain.TicketState", converter: "App.Persistence.StateConverter");
scalar Code extending String @max_length(3) @csharp("App.Persistence.Code");   # the type is its own converter
```

The first argument names the type, and `converter:` the class that converts it; without `converter:`, the type converts
itself. Both are full names of C# types, without `global::`, type arguments or `?` (`ORM395`). The value type needs at
least the accessibility of the generated types (`public`, or `internal` under
`<GoodbAccessibility>internal</GoodbAccessibility>`), while a separate `converter:` class may be `internal` in the same
assembly (or visible through `InternalsVisibleTo`) under either accessibility. `@csharp` goes on a `scalar` only, with
no database before it.

The converter implements `IDatabaseConverter<TValue, TDatabase>` of `Goodb.Abstractions.Mapping`, where `TDatabase` is the
C# type of the base in the table of [Value Types](#value-types):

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
`into` records, `returning`, `with` bindings, `let`, and the value of `Min` and `Max`. An optional one is `Email?`, for a
class and for a struct, and null never reaches the converter. What a `with` binding holds is optional only where the member
that it returns is.

A unit of any file of the module declares a parameter with the name of the scalar (or an alias of it), and it then has your
type: `email: Email`, `email: optional Email`, `ids: List<Email>`. A list holds no null: one is refused when the statement
is bound. A parameter declared with the base, such as `email: String`, stays a `string` and is bound as it is.

A session value declared with the scalar (`session tenant: TenantId;`) has your type in the record that opens a session and
in what a unit selects. An item of a `Map` of entities has the types of its members. A collection that is read from an
entity, such as `Set<String>(from: Contact, value: email)`, holds values of the base that it is declared with.

`@csharp` and `@postgres::column_type` go on one scalar: the converter gives the value of the base, and the SQL casts it to
the type of the column.

In the database everything is that of the base: comparisons, ordering, checks, defaults, and the literals of a unit
(`where t.state == "open"`). What is computed, such as arithmetic, a text function, `Sum`, `Average` or a function of the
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

```goodbql
scalar UserId extending Long @csharp("Domain.UserId", converter: "App.UserIdConverter");

entity User { id: UserId @primary @generated; name: String; }
entity Badge { id: Long @primary @generated; owner: User; }

mutation add_user(name: String) { insert User u { u.name = name } }
mutation import_user(id: UserId, name: String) { insert User u { overwrite u.id = id, u.name = name } }
mutation add_badge(owner: UserId) { insert Badge b { b.owner = owner } }
query badges_of(owner: UserId) { from b in Badge where b.owner == owner select b }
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
| `Badge.owner` | `owner_id`, `bigint` (`INTEGER` on SQLite) | `OwnerId`, a `Domain.UserId` |

- `add_user` gives the whole `User`, as every `insert` without `returning` does, and its `Id` is a `Domain.UserId`.
  `returning u.id` gives the `Domain.UserId` alone.
- A `with` binding holds the generated key, which a later `insert` takes:
  `with user = (insert User u { u.name = name }) insert Badge b { b.owner = user }`.
- `matched by … else` and `returning` work as with a key of the language.
- `session.GetAsync<User>(id)` takes a `Domain.UserId`. The number itself throws `InvalidCastException`.
- `overwrite` writes a key that exists already. On PostgreSQL it does not move the sequence:
  [see what to do after an import](queries-and-mutations.md#writing-over-a-filled-value).
- [`b.owner == owner`](queries-and-mutations.md#a-reference-compared-with-its-key) compares the foreign key.

Two things are not possible:

- **`@generated` over a `String` or a `Uuid`** is `ORM155`: only `Short`, `Int` and `Long` are filled by the database. Give
  such a key yourself.
- **A C# type of several columns.** A scalar is one column. For a key of several, declare a
  [composite key](#references-to-a-composite-key): its parts may each have a type of yours.

## Bytes

`Bytes` is binary content, such as a file, a digest or a key of a cipher: `bytea` on PostgreSQL and `BLOB` on SQLite.

```goql
entity Attachment {
  id: Uuid @primary;
  content: Bytes @max_length(1048576);
  digest: Bytes @unique;
  preview: Bytes?;
}
```

- `==` and `!=` compare the content in the database, and `x in list` takes a `List<Bytes>` parameter. `Length` counts bytes,
  written `a.content.Length` or `a.content.Length()`; a `@check` has no `Length`, so bound it with `@max_length`,
  `@min_length` or `@length`, which count bytes too.
- An empty value is not a missing one.
- There is no literal, so no `@default`: pass a parameter. For a required `Bytes` column, `migration create` writes three
  steps: the column as optional, a `todo;` to replace by the SQL that fills it, and the column as required.
- Nothing orders it (`order by`, `<`, `Min`, `Max`), and it is no `@primary` or `@concurrency`, no `key:` of a collection and
  no element of a [collection of values](#collections-of-values). C# compares a `byte[]` by reference, so a lookup by it in
  memory would miss. `@unique` works.
- **The generated records compare references.** Two results with the same bytes are not `Equals`; compare them with
  `SequenceEqual`, or give a `scalar` over `Bytes` a [type of your own](#types-of-your-own-in-c) that compares by content.
- In a collection of a shape, SQLite sends the rows as JSON, which holds no bytes: each value travels as twice its size in
  hexadecimal text and is decoded as it is read. PostgreSQL sends an array of `bytea`.

## JSON

Two types hold a JSON document. Both are `string` in C#, and both take any valid document:

| | `Json` | `JsonText` |
| --- | --- | --- |
| PostgreSQL column | `jsonb` | `json` |
| SQLite column | `TEXT` | `TEXT` |
| Gives back the exact text | On SQLite only: PostgreSQL reorders keys and drops spacing and repeated keys | Yes |
| `==` and `!=` in filters | Yes | No (`ORM041`) |
| `unique`, `one_of`, `check` with `==` or `!=` | Yes | No (`ORM030`) |
| Sorting, `<`, `>` (`ORM041`), `primary`, `concurrency` (`ORM030`) | No | No |

Use `Json` unless the text itself matters, as in a signed payload or an audit record. On SQLite `==` compares the text of a `Json`, so the
same document with its keys in another order is different.

## Check Constraints

`@check(…)` takes the same [predicates](queries-and-mutations.md#predicates) as `where`, over the members of the entity,
with no parameters. Unlike `where`, it accepts a text literal for a date, time or UUID, which the database reads. A single `=` is not
accepted.

A `check` also computes: `+ - * / %` and `& | ~` over whole numbers, and `+ - * /` over `Double`. `&` and `|` bind between
comparison and `+ -`, as both databases read them, so `n & 1 == 0` is `(n & 1) == 0`. What the two databases would compute
differently is refused (`ORM132`): arithmetic on a `Decimal` or a `Float` (SQLite computes both in another way), `%` of a
number with a fraction, `+` of two texts, a condition that is not one, and calls, `like` and `? :`. A text that does
not parse is a syntax error (`ORM001`, `ORM020`). A
[schema that runs on PostgreSQL alone](#a-schema-that-runs-on-postgresql-alone) computes more.

A check passes where its condition is unknown, which is what a missing value makes of a comparison: a row without a
`level` passes `@check(level <= 5)`. `??` says what a missing value counts as, with the rule of
[`??`](queries-and-mutations.md#choices): `@check((level ?? 0) <= 5)`. A `??` over a `Decimal` or a `Float` is `ORM132`,
as SQLite would compare it in another way than the column; a policy of `@postgres::policy` and a schema of PostgreSQL
alone take it.

A check computes in the types C# gives, so `b * b` over two `Byte` or `Short` columns is an `Int` and `n + 0.5` over a `Long`
is a `Double`. Where PostgreSQL would compute in a narrower type, or exactly, the definition states the type
(`CAST("b" AS integer) * "b"`), and only there. `EnsureCreated` and the migrations leave a constraint that exists as it is,
also when a later version of Goodb would write it in another way: replace it with a `sql` block. Whole numbers
written together stay whole, as in C#: `price >= 1 + 2` compares with 3, and `1 / 2` is 0. A computation of them that
[leaves its type](queries-and-mutations.md#computations-over-literals) is refused (`ORM132`).

A division by a column is not the same on the two databases. Where `d` is 0, `n / d > 0` or `n % d > 0` fails the statement on
PostgreSQL, while SQLite computes NULL, which a check accepts. Add `d != 0` to the condition to refuse the row: PostgreSQL may
still report the division first, so the error differs, but both refuse.

A literal compared with a `DateTime` or a `Decimal` follows the rules of those types, below.

### Checks Written In SQL

What GoodbQL cannot say is written in SQL, and says so with `language: "sql"`:

```goql
@check(issued_at <= due_at, name: "invoice_dates")
@check("length(code) = 11", language: "sql", name: "code_length")
@postgres::check("code ~ '^[0-9]+$'", language: "sql", name: "code_digits")
@postgres::check(amount > 0, name: "positive")
entity Invoice { id: Long @primary; code: String; amount: Int; issued_at: Date; due_at: Date; }
```

- **Without `language:` the condition is GoodbQL**, which the build checks. Write it without quotes, as in the first
  line; `@check("amount > 0")` means the same. `language:` takes `"goql"`, the default, and `"sql"` (`ORM500`).
- **SQL is a text** (`ORM501`) and has to have a `name:` (`ORM502`). The text is written into the definition as it is,
  with `\"` read as a quote, in parentheses. Goodb does not read it: it only refuses what would leave the parentheses, an
  unmatched parenthesis, a `;` or a comment outside quotes, or a quoted text that is not closed (`ORM503`). It names
  columns, not members.
- **An SQL that the database refuses is found when the migration runs**, or when `EnsureCreated` creates the table, not by
  the build. `@check` without a prefix gives the same text to both databases, so both have to understand it.
- **A prefix keeps a check to one database**, whatever its language: `@postgres::check`, `@sqlite::check`. A name may be
  written once for each database, for a rule that each spells its own way; otherwise a repeated name is `ORM032`.
- It stands before an entity, an abstract entity or a trait, and on a member, where the SQL still has to name the column.
  It does not stand on a `scalar` (`ORM504`), whose members have columns of different names.
- A rename of a column leaves the SQL as it was written: see [migrations](migrations.md#checks-written-in-sql).

## DateTime

A `DateTime` is an **instant, in UTC**, on both databases and on every path: parameters, literals, `std::now()`, entities,
shapes and collections.

- **Writing.** A `Utc` value is stored as it is and a `Local` value is converted to UTC. An `Unspecified` value does not say
  which instant it is: it throws `ArgumentException` before anything is sent. Say what it is with
  `DateTime.SpecifyKind(value, DateTimeKind.Utc)` or `DateTimeKind.Local`.
- **Reading.** Every value comes back with `Kind = Utc`.
- **Precision.** Microseconds: finer digits are cut off, on both databases.
  The last microsecond of year 9999 stands for `DateTime.MaxValue`, which PostgreSQL holds as `infinity`; a bound of a
  constraint that is cut to it means the same, for `DateTime` and `LocalDateTime`.
- **Literals** say their offset, such as `"2024-01-31T13:45:00Z"` or `"2024-01-31T10:45:00-03:00"`, in an assignment and in a
  constraint. Anything else is a build error (`ORM046`).
- **Storage.** `timestamptz` on PostgreSQL. On SQLite, `TEXT` in the fixed format `yyyy-MM-dd HH:mm:ss.ffffff` (UTC, no
  offset), so that the order of the texts is the order of the instants. `std::now()` produces the same format, to the
  millisecond that SQLite's clock has.

For a date and time of day with no zone, such as an appointment or opening hours, use `LocalDateTime`.

### Values Stored By Earlier Versions

- **Values written from local time stay wrong.** Earlier versions stored a `Local` or `Unspecified` value as its wall-clock
  time, without converting it. Nothing in the database tells those rows apart, so Goodb does not change them: they are read as
  UTC. If you know which rows they are and which zone wrote them, correct them yourself.
- **SQLite text of another width.** Old rows are read correctly, but filters, ordering and uniqueness compare the texts, and
  `2024-01-01 10:00:00` is not the same text as `2024-01-01 10:00:00.000000`: a filter by equality misses the row, and `>=`
  leaves out a row that is exactly on the bound. Rewrite the old rows, once for each `DateTime` column (the table of entity
  `Meeting` of module `calendar` is `calendar.meeting`):

```sql
UPDATE "calendar.meeting"
SET "at" = substr(CASE WHEN length("at") = 19 THEN "at" || '.' ELSE "at" END || '000000', 1, 26)
WHERE "at" GLOB '????-??-?? ??:??:??*' AND substr("at", 20) NOT GLOB '*[^.0-9]*';
```

A text with a `T` or an offset was not written by Goodb from a `DateTime` parameter, so the statement leaves it alone.

- **Constraints.** A `check` that compares a `DateTime` with a literal now generates another expression. A table that
  already exists keeps the old one until you replace it, with a `sql` block of a migration.

## LocalDateTime

A `LocalDateTime` is **what a clock on the wall shows**, without a zone: an appointment at 09:00 stays at 09:00, wherever it
is read. It is a `System.DateTime` in C#.

```goql
entity Appointment {
  id: Uuid @primary;
  starts: LocalDateTime @min("2000-01-01T00:00:00");
  cancelled: LocalDateTime?;
}
```

| | `DateTime` | `LocalDateTime` |
| --- | --- | --- |
| Means | An instant | A date and time without a zone |
| PostgreSQL column | `timestamptz` | `timestamp without time zone` |
| SQLite column | `TEXT`, in UTC | `TEXT`, as written |
| `Kind` to write | `Utc` or `Local` | `Unspecified` |
| `Kind` read back | `Utc` | `Unspecified` |
| `std::now()` | Yes | No (`ORM049` assigned, `ORM048` compared) |
| Literal | `"2024-01-31T13:45:00Z"` (`ORM046`) | `"2024-01-31T13:45:00"` (`ORM050`) |

- **Writing.** A `Utc` or `Local` value throws `ArgumentException` before anything is sent, since storing it would drop its zone.
  Convert it to the zone you mean, then use `DateTime.SpecifyKind(value, DateTimeKind.Unspecified)`. `new DateTime(2024, 1, 31, 9, 0, 0)`
  is already `Unspecified`.
- **Mixing** the two types in a filter, an assignment or a `check` is a build error (`ORM048`; `ORM044` through a `with` binding).
- **Precision.** Microseconds, as for `DateTime`. On SQLite the text is `yyyy-MM-dd HH:mm:ss.ffffff`, so it sorts by time.
- **Changing** a member from one type to the other is a change that `migration create` leaves to you, as a `declare` with a
  `todo`. The values are not converted for you: only the application knows which zone they are in.

## Decimal

A `Decimal` compares, sorts and is unique by its numeric value on both databases, with all the digits of `decimal`.

- **Storage.** `numeric` on PostgreSQL; `TEXT` on SQLite, because SQLite has no exact decimal type.
- **The SQLite collation.** Goodb compares that text with a collation of its own, `goodb_decimal`, which it registers on every
  connection it opens. The column is declared with it, and every filter and `order by` on a `Decimal` names it. Comparing
  is several times slower than on an integer; an index (from `primary` or `unique`) serves equality and range filters.
- **Literals** are read as `decimal`, never as `double`. A literal that `decimal` cannot hold is a build error: `ORM047`
  in a `check` or an assignment, `ORM065` in `where`.
- **Other tools** can open the file and read the rows, but cannot evaluate an expression, an index or a constraint that names
  the collation: a `where` or `order by` on the column, and a write to a table that has an index or a check on it, fail with
  `no such collation sequence: goodb_decimal`.
- **A value computed beyond what a `decimal` holds**, in size or in digits, compares and sorts by its number. Earlier
  versions ordered it as text; a database that indexed such a value needs `REINDEX goodb_decimal`.
- **Text that is not a number**, written by another tool, sorts after every number, by its bytes. Reading such a row fails.
- **Tables created by earlier versions** have the column without the collation. Filters and `order by` are numeric all the same,
  because they name it, but those tables keep their old indexes and constraints, which compare text: a filter cannot use the
  index, a `check` with a bound may accept or reject the wrong values, and `1` and `1.0` can be told apart by `unique` if
  another tool wrote them. `EnsureCreated` does not change a table that exists. To get the new definition, create the table
  again and copy its rows, with the collation registered on the connection that does it.

## Constraint Names

A constraint takes the name given with `name: "…"` in its annotation. Otherwise the generator names it `{table}_{column}_{kind}`. PostgreSQL keeps
63 bytes of a name, so a generated name that is longer keeps its beginning and its kind, with a hash of the whole name
between them. A name given with `name:` is used as written, so two that are the same in their first 63 bytes are one name
and a build error (`ORM032`). The same holds for two columns of an entity, the key of a reference (`owner_id`) among them,
and for two tables of a module (`ORM013`).

Two constraints of a table can come to one generated name, as two `check`s declared on an entity do. One that repeats
another is left out. When they say different things it is a build error (`ORM032`), and one of them needs a `name:`.
The generator does not number them, because a number would change with the order of the declarations.

A `unique` over the columns of the key adds nothing, and PostgreSQL keeps one constraint for both, so it is left out. When
a member declares the key without a name and the `unique` has one, the key takes that name.

A table that was created before names were shortened holds the long name cut by PostgreSQL. A migration that renames or
removes such a constraint looks it up by that cut name. `EnsureCreated` adds no constraint to a table that exists.

## Indexes

```goql
entity User { id: Long @primary; }

@index(tenant_id, created_at desc)
@index(status, where: status == "open", name: "ix_ticket_open")
@unique(venue, name, where: deleted_at is null)
@index(owner)
entity Ticket {
  id: Long @primary;
  tenant_id: Long;
  created_at: DateTime;
  status: String;
  venue: String;
  name: String;
  deleted_at: DateTime?;
  email: String @index;
  owner: User;
}
```

`@index` changes nothing in the C# or in what a query means. It is created on both databases, by `EnsureCreated` and by
[migrations](migrations.md#indexes).

- In front of an `entity`, `@index` names the members in the order of the index, each followed by `asc` or `desc` if wanted.
  After the type of a member, it indexes that member alone and names none. An `abstract entity` and a `trait` give their
  indexes to who extends them, each over its own table.
- A reference stands for its columns. A collection of values is one column and may be a member; a collection of entities
  and a `JsonText` may not (`ORM508`), and neither may a member named twice.
- A column that several members bring, as [references that share](#references-that-share-members-of-the-owner) a tenant do,
  is in the index once, at its first place. A member that adds no column is refused (`ORM508`): write `@index(tenant_id, child)`, not `@index(child, tenant_id)`.
- `where:` indexes only the rows that meet a condition, written as that of [`@check`](#check-constraints) without quotes.
  It reads the members of the entity alone: a path through a reference, a subquery, a parameter, `std::now()` and
  `session::` are refused (`ORM509`), as the databases refuse them.
- What GoodbQL cannot say is written in SQL, as in a [check](#checks-written-in-sql):
  `@index(at, where: "deleted_at IS NULL", language: "sql", name: "ix_live")`, and the same on `@unique(…, where:)`. It
  names columns, takes a `name:` (`ORM502`), and the database reads it, not the build. A renamed column leaves the text as
  it was: remove the index and add it with the new name in that migration, or SQLite refuses to build the table again.
  Such an index in a `trait` that two entities extend would have one name twice (`ORM032`).
- Members have no `nulls first` or `nulls last`: each database keeps its own place for NULL.
- There are no operator classes, expressions or functions as members.
- A name that is not given is `{table}_{columns}_idx`, cut at 63 bytes with a hash where it does not fit. On SQLite,
  which has one set of names for the whole file, the derived name of an index of a table without `@table` starts with the
  module, as the table does. Two declarations that say the same are one index; two that say something else and would have
  one name are `ORM032`, and one of them needs `name:`.
- `EnsureCreated` creates, on a table that exists, the indexes that are missing by name, and leaves the others. It fails, and
  makes nothing, where such a table has no column for one or holds rows that a partial `@unique` refuses. For each index
  that is missing, PostgreSQL asks for the owner of the table, and holds back writes to it until `EnsureCreated`
  ends: where that matters at the start of an application, use migrations.
- Goodb creates no index that the schema does not say, not even for a [foreign key](#foreign-keys).

### Partial Unique Indexes

`@unique(…, where: …)` says that no two rows that meet the condition are alike. It is an index and **not a constraint**:
no foreign key, `Map` key or `GetAsync` relies on it. It takes no `desc`, its derived name ends in `_key`, and `@primary`
takes no `where:`.

An [upsert](queries-and-mutations.md#upsert-matched-by--else) may name its members after `matched by`; the build writes the condition of
the index.

### What Only PostgreSQL Has

```goql
@postgres::index(tags, using: "gin")
@postgres::index(venue, include: (status, name))
entity Event {
  id: Long @primary;
  venue: String;
  status: String;
  name: String;
  tags: List<String>;
}
```

`using:` is `"btree"`, `"hash"`, `"gin"`, `"gist"` or `"brin"`, and `include:` is a member, or members in parentheses, that
the index carries without ordering by them. SQLite creates nothing for `@postgres::index`. The build refuses (`ORM510`)
`desc` with a method other than `btree`, several members with `hash`, `include:` with a method other than `btree` and
`gist`, a member whose columns are all in the key of the index and is in `include:`, `using:` or `include:` on `@index` or `@unique`, and
`@sqlite::index`. Whether the method can index the type of a column is left to PostgreSQL: `gin` over a `String`, say,
needs an extension.

## Assigned Values

What a mutation assigns to a member is checked when the project is built, and a literal is turned into a C# value of the
member's type, so both databases receive the same thing:

| Member | Literal |
| --- | --- |
| `String` | `"text"` |
| `Char` | `"x"`, one character |
| `Byte`, `Short`, `Int`, `Long` | `42` or `-42`, within the range of the type |
| `Float`, `Double` | `1.5` or `-1.5` |
| `Decimal` | `1.5` or `-1.5`, in quotes or not |
| `Uuid` | `"0f8fad5b-d9cb-469f-a165-70867728950e"` |
| `DateTime` | `"2024-01-31T13:45:00Z"`, with its offset |
| `LocalDateTime` | `"2024-01-31T13:45:00"`, without one |
| `Date` | `"2024-01-31"` |
| `Time` | `"13:45:00"`, cut to the microsecond |
| `Bool` | `true` or `false` |
| `Json`, `JsonText` | A JSON document in quotes, with `\"` before each of its quotes: `"{\"name\": \"Ada\"}"`. A `Json` takes no `\u0000`, no half of a surrogate pair and no number with more than 131072 digits before the point or 16383 after it. In a schema, only `\"` is an escape of GoodbQL, so the escapes of the JSON are written once, as `\n`, and a quote inside one of its strings as `\u0022` |

A literal of a constraint has the type of its member too. A `Date` or a `Time` bound, in `min`, `max`, `range`, their
exclusive forms, `one_of` or `check`, is written in quotes and reaches the DDL as a date or a time. A bound of `min`,
`max`, `range` or their exclusive forms on a `Float` or a `Double` is a number within the range of the type.

Bounds and allowed values may be negative (`@range(-5, 5)`) and may have an exponent (`@max(1.5e-3)`), which no query or
mutation takes. A numeric member takes unquoted numbers, a `String` or a `Char`
quoted text, a `Bool` `true` or `false`, and anything else is `ORM058`. A constraint with more or fewer arguments than it
takes, or with a length that is not a whole number, is `ORM118`. A value of `one_of` is one that the member can hold,
so a fraction, an exponent or a number out of range on an integer member, and a text of more than one character on a `Char`,
is `ORM058`, as in a `check` with `in`; a bound is only compared with, and `@max(2.5)` on an `Int` is taken. In front of an entity only `@check`, and `@unique` and
`@primary` with the names of members, exist; any other constraint there is `ORM036`. A constraint of a member is
about that member alone, so `@unique(a, b)` or `@primary(a, b)` there is `ORM036` too.

A unit that writes a value that `one_of` does not list, or compares a member with one by `==`, `!=` or `in`, is a build
error (`ORM425`): the value is never stored, so it is never found. This looks at values written in the unit, not at
parameters, and not at a column of another [type](#column-types), which may compare otherwise. `<` and `>` take any value
of the type, and so does what a comparison falls back to by `??` or `? :`, as in `u.role == (role ?? "")`, which may be
meant to match no row. What an assignment falls back to is written, so it has to be listed. A member of an
`external entity` is left out, as its table is not asked for its constraints, and so is one of a trait that such an
entity extends. In a database that was taken over without the constraint, rows may
hold another value: pass it as a parameter to find them.

A comparison in a `check` follows the same rule: a member is compared with a literal of its type (`n > "5"` over an `Int` is
`ORM058`), and with a member whose type compares on both databases, which is its own type, another number for a number (but not a `Decimal` with a `Float` or a `Double`), and
`String` with `Char`. A `Bool` is written as `@check(done)` or `@check(!done)`. A `check` nests and chains only as far as
any [expression](queries-and-mutations.md#predicates) does.

## Tables The Build Refuses

| Code | Case |
| --- | --- |
| `ORM030` | A concurrency token that is not a number |
| `ORM155` | `@generated` on anything but a `Short`, `Int` or `Long` member that alone is the primary key |
| `ORM156` | `@default` on a `@generated` or `@concurrency` member, on a key (but that of a session value on a key of several members), or `std::now()` on a member that is no `DateTime`. A value that the member cannot hold is `ORM058` |
| `ORM157` | `@concurrency` on an optional member or a member of the key |
| `ORM032` | Two tables, constraints or indexes that would have one name in the database, in one file or in two. Every constraint counts in the names of its table; tables, `unique` and `primary` also in those of the schema. Names are compared as PostgreSQL cuts them (63 bytes) and without regard to case, and schemas exactly, which are those that `@schema("…")` and `@table("…", schema: "…")` give. SQLite has no schemas, so the name of an index has to be the only one among the tables and indexes of all modules, also in a project of PostgreSQL alone; it names no constraint in a schema, and asks for nothing more of one |
| `ORM036` | More than one primary key (several members are one key with `@primary(a, b)`), an optional member in a key, a member named twice, or a line break in a database name |
| `ORM013` | An entity declared twice in a module, or two entities that would be one table |
| `ORM131` | Two entities of a module whose names differ in case alone, even with two table names |
| `ORM133` | An entity with no value and no reference to one entity |

A `Time` is held to the microsecond on both databases, parameters included: the seventh decimal of a `TimeOnly` is dropped.

A `Date` or `Time` literal in `one_of` or `check`, and a bound at the first or last value of a type, are now written
differently in the DDL. A table that already exists keeps the old constraint until you replace it, with a `sql` block of a
migration.

A `Uuid` literal in a constraint is checked too, and written in the form SQLite stores a key in (upper case), which is what
a `Guid` parameter is bound as. A constraint that already had one stays until you replace it. On SQLite, a key
that another tool stored in lower case is still another text.

`std::now()` is an instant: it goes into a `DateTime`, or, assigned alone, into a `String` as the text each database writes
it. Units also [compare and compute with it](queries-and-mutations.md#stdnow). On any other
member, `Date` and `Time` included, it is a build error (`ORM058`; `ORM049` for a `LocalDateTime`).

A reference takes the literals of the key it points to, and a custom scalar those of its base type.

A parameter has the type of the member. The one exception is a narrower number of the same family, which loses nothing:
`Byte`, `Short` and `Int` go into the larger integers, and `Float` into `Double`. Anything else is `ORM058`.

## Primary Keys And Concurrency

```goql
entity Account {
  id: Uuid @primary;
  balance: Decimal;
  version: Int @concurrency;
}
```

The primary member is the entity identity. An entity has one primary key. A key of one member may also be declared on the
entity, `@primary(code)`, and means the same. A key of several members is declared there,
`@primary(order, line)`; see [composite keys](#references-to-a-composite-key). A second
primary key is a build error (`ORM036`).

A `@concurrency` member is a number that is not optional and no part of the key (`ORM030`, `ORM157`). Goodb writes 0 at
the insert and adds 1 in every `update` of the entity, in the same statement, so no command assigns it (`ORM158`). Goodb
does not add a condition: the mutation says which version it expects, and a result of zero rows, or `null` with
`returning`, means that someone else changed the row first.

```goql
mutation set_balance(id: Uuid, version: Int, balance: Decimal) {
  update Account a
  where a.id == id && a.version == version
  set { a.balance = balance }
  returning a.version
}
```

A `Byte` version stops at 255, where the update is an error of the database. A `Short` stops at 32767 in the same way on
PostgreSQL; SQLite stores the number, and reading it fails. A `Float` no longer counts past 2^24, nor a `Double` past
2^53. Use `Int` or `Long`.

## Values That The Database Or The Schema Fills

```goql
entity Order {
  id: Long @primary @generated;
  created_at: DateTime @default(std::now());
  status: String @default("open");
  total: Decimal;
}
```

`@generated` stands on a `Short`, `Int` or `Long` member that alone is the primary key. The column is
`GENERATED ALWAYS AS IDENTITY` on PostgreSQL and `INTEGER PRIMARY KEY AUTOINCREMENT` on SQLite. Over a table that exists,
a `serial` column and either kind of identity work, `overwrite` included. A migration creates such a column with a new
table; for a member that gains or loses `@generated` in an existing table, `create` writes a `declare` with a `todo`, and
you write the SQL. A `Uuid`
key, a computed column and a value from a trigger are not supported.

`@default(value)` takes a literal of the type of the member, checked as the values of `@min` and `@one_of` are,
`std::now()` for a `DateTime`, or a [function of the database](#a-default-that-a-function-gives). The member of the [`index`](#list-with-an-index) of a `List` is filled too, by the next
position. The insert writes the value, so it holds over a table without the default; the DDL and the
migrations also give it to the column, so a required member with a default can be added to a table that has rows. In a
JSON default each quote is written `\"`: `@default("{\"a\": \"b\"}")`.

A key has no default, with two exceptions. A member of a key of **several** members may take a
[session value](multi-tenancy.md#the-tenant-in-the-key), `@default(session::tenant_id)`, and the only member of a key may
take a [function](#a-default-that-a-function-gives), since each row gets another value. A literal or `std::now()` on a key,
a session value on a key of one member, and a function on a part of a key of several, are `ORM156`. A reference takes no
`@default`.

### A Default That A Function Gives

```goql
module app;

function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7";
function next_code(prefix: String): String = "public.next_code";

entity Product {
  id: Uuid @primary @default(uuidv7());
  code: String @default(next_code("P"));
}
```

`@default` calls a [function](#functions-of-the-database) that the module where it is written declares, or one of
another module, written with its name: `@default(platform.uuidv7())`. Goodb has no function of its own here: who reads
the schema sees that the database has it.

A trait or an `abstract entity` brings its defaults to whatever extends it, and each goes on calling the function of the
module that declares it. The module that extends it declares nothing, and a function of the same name there changes
nothing:

```goql
module platform;

function new_id(): Uuid = postgres::"pg_catalog.uuidv7";

trait Identified { id: Uuid @primary @default(new_id()); }
```

In another module, `entity Menu extending platform.Identified { name: String; }` is all there is to write: the `id` of a
`Menu` is filled by `platform.new_id()`.

`platform::new_id()` is `ORM156`: a module takes a `.`.

- The arguments are literals alone: a text, a number, `true` or `false`. A member of the row, a session value or another
  call is `ORM525`.
- The result has the type of the member, and one declared with `?` needs an optional member (`ORM156`).
- An `insert` that leaves the member out calls the function in its statement, once for each row, and returns the value
  that was written; a `with` binding holds it. Assign the member to write your own value: no `overwrite` is needed, as
  the member is not `@generated`.
- The column has the call as its `DEFAULT`, so a row that another program inserts gets a value too.
- A `matched by` over a key that is such a member, which the insert does not assign, can meet no row (`ORM526`). Over
  a `@unique` member it is accepted: a function such as the user of the session gives the same value to several rows.
- A [shared part](#references-that-share-members-of-the-owner) of a key that a function fills is compared by calling the
  function again, so a function that gives another value each time cannot fill one: assign it.

On SQLite the function is one that the application registers on each connection (`ConfigureConnection` of
`SqliteOptions`), or one of SQLite itself. The column has the default, so:

- a program that inserts without the function registered fails with `no such function` (reads and updates still work),
  and so does `goodb migration apply` when it has to give a value to rows that are there;
- `PRAGMA trusted_schema=off` refuses a function of the application in a default;
- register a function that gives a new value without `isDeterministic`, or SQLite calls it once for many rows;
- a `Uuid` is a text in upper case in SQLite: a function that gives one returns `id.ToString("D").ToUpperInvariant()`.

A function with no name for SQLite is left out of the SQLite column, and a unit that would call it throws
`NotSupportedException`, as a [call](#functions-of-the-database) does.

#### A UUID Of Version 7

Keys of version 7 are ordered by time, which keeps an index compact. There are two ways to have one:

- **from the database**, with `function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7";` and `@default(uuidv7())`
  (PostgreSQL 18; on an older one, `gen_random_uuid()` gives version 4);
- **from the application**, with no default, passing `Guid.CreateVersion7()` to the mutation. This works on every
  database.

```csharp
await session.AddProduct(Guid.CreateVersion7(), "chair");
```

Who may assign what, `overwrite`, and upsert are in
[queries and mutations](queries-and-mutations.md#values-the-schema-fills). The entity stays as it was: a `@generated`
member is `required` in C#, because an entity is what a query returns.

A unique constraint over several members is written on the entity. It may name a single reference, which stands for its foreign key:

```goql
@unique(warehouse, code)
entity Shelf {
  id: Int @primary;
  warehouse: Warehouse;
  code: String;
}
```

The primary key and each unique constraint are the keys an [upsert](queries-and-mutations.md#upsert-matched-by--else) can name in `matched by`.

## References

A single reference is written as the target entity type, with `?` when it may be missing:

```goql
entity Post {
  id: Uuid @primary;
  author: User;
  reviewer: User?;
}
```

The generated entity holds the key of the target, not the target: `Guid AuthorId` and `Guid? ReviewerId`, or one property
for each part of a [composite key](#references-to-a-composite-key). To read the target,
a query names what it needs of it, and gets it in the same round trip:

```goql
query posts_with_author() {
  from p in Post
  where p.author.email != ""
  select p { id, author: { email } }
}
```

### Foreign Keys

A single reference is a foreign key on both databases, named `{table}_{column}_fkey` (with one `_{column}` for each column
of a composite key), such as `article_writer_id_fkey` (a name over 63 bytes, the limit of PostgreSQL, keeps its beginning
and ends in a hash). The column has the type of the key. Without `@when_deleted`, a write that refers to a row that does
not exist fails, and so does the delete of a row that is referred to (the default rule, `NO ACTION`).

`@when_deleted(delete)` and `@when_deleted(null)` choose the `ON DELETE` rule of the foreign key:

```goql
entity Contract {
  account: Account @when_deleted(delete);   # ON DELETE CASCADE: deleting the account deletes its contracts
  lead: Lead? @when_deleted(null);          # ON DELETE SET NULL: deleting the lead clears lead_id
}
```

- **Where it goes.** Only on a to-one reference that produces a foreign key (including in an `abstract entity`, in a
  `trait`, and pointing to an `external entity`). It is refused on value members, collections, `external entity` members,
  and with any word other than `delete` or `null` (`ORM595`). It takes no database prefix and cannot be repeated (`ORM107`).
- **`null` requirements.** `@when_deleted(null)` requires an optional reference (`Target?`), and none of its own columns
  may be part of the primary key (`ORM596`).
- **Shared columns.** For a [reference that shares columns of its owner](#references-that-share-members-of-the-owner)
  (`Lead(tenant_id: tenant_id)?`):
  - `@when_deleted(delete)` emits `ON DELETE CASCADE` on both PostgreSQL and SQLite with no restriction.
  - `@when_deleted(null)` emits `ON DELETE SET NULL ("lead_id")` (PostgreSQL 15+), clearing only the reference's own columns
    while keeping the shared owner columns intact. Because SQLite has no column-scoped `SET NULL`, it is `ORM597` unless the
    project sets `<GoodbDatabase>PostgreSql</GoodbDatabase>`.
- **What the database does by itself.** Cascade and set-null actions are executed by the database engine, outside Goodb's
  generated queries and mutations:
  - **Row-level security policies do not hold it.** On PostgreSQL, `ON DELETE CASCADE` and `ON DELETE SET NULL` bypass
    `@postgres::policy` (including `force: true`): deleting a parent row deletes or nulls referencing rows even when a policy
    hides them from the current session.
  - **A counted `@concurrency` member does not count.** `ON DELETE SET NULL` updates referencing rows without incrementing
    their `@concurrency` version.
  - **Affected row count is only the deleted table.** A `delete` mutation returns the number of rows removed from its own
    table, not cascaded or nulled children.
  - **Triggers run.** Database `AFTER DELETE` and `AFTER UPDATE` triggers on referencing tables fire when rows are cascaded
    or nulled.
  - **An index over the reference matters for speed.** Deleting a referenced row looks up referencing rows by the foreign
    key columns. Without an index (`account: Account @index @when_deleted(delete);`), both PostgreSQL and SQLite scan the
    referencing table on every parent delete.

A reference holds the key of its target, so a single reference to an entity without a key is a build error (`ORM166`): mark a
member of the target with `@primary`, or declare a value member instead. A reference to an abstract entity is an error too (`ORM096`).

- **No index on PostgreSQL.** PostgreSQL does not index the referencing column by itself, and Goodb does not create the index.
  Without it, a filter by the reference, a collection read, and the delete of a referenced row scan the table. Say it
  where that matters: `writer: User @index;`, or [`@index(writer, …)`](#indexes) in front of the entity.
- **References in both directions.** An entity may refer to itself, and two entities to each other. The constraints are checked
  by each statement, not at commit, so one of the two references has to be optional (`Team?`): insert that row first without
  it, then set it. Deleting them needs the same step the other way round. A row with a required reference to its own entity can
  only be inserted referring to itself or to a row that is already there.
- **SQLite.** The provider turns `foreign_keys` on for every connection it opens, and refuses a connection string with
  `Foreign Keys=False`. Other tools that write to the same file have to turn it on themselves.

#### Databases Created By Earlier Versions And Changing Delete Rules

`EnsureCreated` gives foreign keys to the tables it creates and leaves a table that exists as it is.

A migration creates the foreign key with the reference, and changing `@when_deleted` recreates the foreign key (it drops no
data by itself and does not require `--allow-destructive`). When rows of the database refer to nothing, as they may where a
reference is added by `restore` or a table is rebuilt, `apply` fails with `ORM244`, names the table and the column, and
changes nothing of that migration. The message has the query that lists those rows; here for `writer: Author` of entity
`Article` of module `app`:

```sql
SELECT child.*
FROM "app"."article" AS child
LEFT JOIN "app"."author" AS parent ON parent."id" = child."writer_id"
WHERE child."writer_id" IS NOT NULL AND parent."id" IS NULL;
```

Correct each row (point it to a row that exists, set it to `NULL` if the reference is optional, or delete it) and apply again.

- **PostgreSQL locks.** Adding a foreign key (`ALTER TABLE … ADD CONSTRAINT … FOREIGN KEY`) takes `SHARE ROW EXCLUSIVE` on
  both the referencing and referenced tables while PostgreSQL scans every row to validate the constraint, blocking concurrent
  writes to both tables. Changing a rule first runs `DROP CONSTRAINT` (which takes `ACCESS EXCLUSIVE`, blocking reads and
  writes until the migration transaction commits) and then validates the recreated foreign key in the same transaction. On a
  large busy table, use a `declare { … } run { postgres::sql { … } }` migration that adds the replacement constraint
  `NOT VALID`, runs `ALTER TABLE … VALIDATE CONSTRAINT` (which takes only `SHARE UPDATE EXCLUSIVE`), and drops the old key.
- **SQLite.** Adding a new single-column reference with `@when_deleted` runs in place (`ADD COLUMN … REFERENCES … ON DELETE …`)
  and can be scripted. Changing `@when_deleted` on an existing reference rebuilds the table (`apply` runs with
  `PRAGMA foreign_keys = OFF`, preserving every child row; `script` refuses the rebuild with `ORM243`).

A database that was taken over by [`baseline`](existing-databases.md#migrations-the-baseline) may lack a foreign key that
the schema has: `baseline` lists it, and nothing adds it later. Where the schema declares `@when_deleted` and the database
has a different delete rule, `status` reports `Diverged` (`ORM598`). Where the schema declares none and the database already
has one (such as `ON DELETE CASCADE` on an adopted database), `status` emits at most a remark and never fails.

### References To A Composite Key

A reference to an entity with `@primary(a, b)` is written as any other. It is held by one column for each part of the key:

```goql
@primary(row, column)
entity Slot {
  row: Int;
  column: Int;
  label: String;
  reservations: Set<Reservation>;
}

@unique(slot, day)
entity Reservation {
  id: Uuid @primary;
  slot: Slot;      # slot_row, slot_column
  moved: Slot?;    # moved_row, moved_column
  day: Date;
}
```

- **Columns.** In the order of the key, each of the type of its part, named after the reference and the part by the naming
  convention (the member of the part, not its `@column`). One foreign key covers them all, and the database refuses a row
  whose values are not together in one row of the target.
- **A part that is a reference** gives the columns of that reference, all the way down (`booking_seat_row`). A key that
  leads back to itself is `ORM340`; a part that leads to no key, or a key of more than 32 columns, is `ORM165`.
- **Optional.** `?` makes every column optional, and a `check` keeps them all null or all set.
- **`@column`** names one column, so it cannot be written on such a reference (`ORM341`). `@check` cannot name it (`ORM342`).
- **C#.** The entity holds `SlotRow` and `SlotColumn`. An entity with a composite key is equal by all of its parts, and
  has a `readonly record struct` for the key: `GetAsync<Slot>(new SlotKey(3, 4))`. No entity of the namespace can have that name (`ORM343`).

A query compares, reads and writes the reference as a whole; see
[references to a composite key](queries-and-mutations.md#references-to-a-composite-key).

**Migrations** take the reference as one member over its columns. A rename of the reference or of a part of the key
renames the columns. Its columns cannot be filled by one value (`= …`): add it optional, fill the columns with `sql`, then
require it. A change of the key of an entity that is referred to is written with `declare`. The columns of a reference that
was kept do not follow a rename of a part: the part takes its name again before `restore`.

Earlier versions refused these references and suggested value members: when you replace those members with the
reference, `migration create` writes a `keep` of the members and the reference as added. A `rename` cannot turn several
members into one.

### References That Share Members Of The Owner

Parentheses after the type of a reference say which of its values members of the owner already hold. Before the colon
stands a member of the target, after it the member of the owner:

```goql
@unique(tenant_id, id)
entity Student {
  id: Uuid @primary;
  tenant_id: Uuid;
}

entity Enrollment {
  id: Uuid @primary;
  tenant_id: Uuid;
  student: Student(tenant_id: tenant_id);   # FOREIGN KEY (tenant_id, student_id) REFERENCES student (tenant_id, id)
}
```

This matters for row level security: PostgreSQL does not apply it when it checks a foreign key, so only a key that
includes the tenant stops a row from pointing at a row of another tenant.

- **What is referred to** is the primary key of the target and the members named. When the names are all in the primary
  key, the foreign key goes to it. Otherwise the target needs a `@unique` over exactly the primary key and them, in any
  order, and the foreign key follows the order of that constraint. Without it, `ORM352` writes the `@unique` to add.
- **Columns.** The members not named get a column each, named as for any reference (`student_id`); the named ones use the
  column of the member of the owner. At least one column has to be the reference's own (`ORM353`).
- **The member of the owner** has the type of the part, which is no `Bytes`, `Json` or `JsonText`, is required, and is neither
  `@generated` nor `@concurrency` (`ORM351`). It may come from a trait or an `abstract entity`, several references may share it,
  and it may be a required reference when the part is a reference to the same entity. A part that is optional cannot be shared.
- **Optional.** The `?` follows the parentheses (`Student(tenant_id: tenant_id)?`; before them it is `ORM354`). Only the
  columns of the reference are optional. With them null there is no reference, whatever the shared member holds: what is
  read of it is null, and `is null` is true.
- A name that the target does not have is `ORM350`.
- **Writing.** A key given to such a reference has to have the shared values of the row, or the write fails and writes
  nothing: see [a key of another owner](queries-and-mutations.md#a-key-of-another-owner).

Every join, navigation, collection, shape and comparison uses all the pairs. What a query or a mutation does with such a
reference is in [references that share members](queries-and-mutations.md#references-that-share-members).

#### A Key Names Every Column It Has

A key that names a reference has all its columns, the shared ones too. With
`enrollment: Enrollment(tenant_id: tenant_id, student_id: student_id)`, `@unique(tenant_id, enrollment, sheet_date)` is
`UNIQUE (tenant_id, enrollment_id, student_id, sheet_date)`. A table made by hand with a unique constraint over
`(tenant_id, enrollment_id, sheet_date)` does not have that constraint, so write the part alone:

```goql
@unique(tenant_id, enrollment.id, sheet_date)
entity Sheet {
  id: Uuid @primary;
  tenant_id: Uuid;
  student_id: Uuid;
  sheet_date: Date;
  enrollment: Enrollment(tenant_id: tenant_id, student_id: student_id);
}
```

- `enrollment.id` is the column that the reference holds for the part `id`, and no other. It is written the same in
  `@unique`, `@primary`, `matched by` (`matched by s.tenant_id, s.enrollment.id, s.sheet_date`) and
  `.goml`. One step only: `a.b.c` and a part that the reference does not have are refused. A part that is a composite
  reference itself has the columns of its own: one that it shares is named by the member that holds it
  (`@unique(grade.tenant_id, grade.enrollment)`).
- An index takes a whole reference alone, and so does `@unique` with `where:`, which is one: `ORM508`.
- `ORM345` is a warning for a key that brings a shared column it does not name. Name the member too
  (`@unique(tenant_id, enrollment, student_id, sheet_date)`), or the part alone. A project that treats every warning as
  an error keeps building with `<WarningsNotAsErrors>ORM345</WarningsNotAsErrors>`.

## A Foreign Key Without A Navigation

A reference needs a column of its own (`ORM353`). `@foreign_key` declares the other foreign keys that a database has: a
second key over columns that are declared already, a key to a `@unique` of the target, or one with an `on_delete:` rule.

```goql
@foreign_key(tenant_id, student_id) -> Student(tenant_id, id)
@foreign_key(room_code, on_delete: "cascade", name: "booking_room_fk") -> Room(code)
@foreign_key(category_id) -> catalog.Category
entity Booking {
  id: Uuid @primary;
  tenant_id: Uuid;
  student_id: Uuid;
  room_code: String;
  category_id: Uuid?;
}
```

It is a constraint alone: no member, no navigation, nothing in C#, and no query changes.

- It stands in front of an `entity`, an `abstract entity` or a `trait`, as many times as needed. Each entity that extends
  the template has it over its own table. An `external entity` takes none (`ORM563`); it may be the target.
- The names on each side are read as `@unique` reads them: a value member, `reference.part`, or a reference for all its
  columns (`ORM558`). The columns are taken in pairs, in the order written, each pair of one type and one column type
  (`ORM559`). Without parentheses the right side is the primary key of the target.
- The right side is the primary key of the target or a `@unique` over exactly those columns, in any order. Otherwise
  `ORM560` writes the `@unique` to add.
- The same columns to the same target as a reference, or the same pairs as another `@foreign_key`, is `ORM562`.
- `on_delete:` is `"cascade"`, `"set_null"` or `"restrict"`; without it, `NO ACTION`. `"set_null"` writes `NULL` in every
  column of the left side, so each has to be optional (`ORM561`). There is no `on_update`.
- `name:` pins the name of the constraint; without it, `{table}_{columns}_fkey`.

What the database does with it, on both databases unless said:

- **With a `NULL` in any column of the key nothing is checked.** The other columns may then refer to nothing.
- **PostgreSQL makes no index on the left side.** Create one where the delete of a referred row has to be fast.
- **The check and the action pass over the [policies](multi-tenancy.md) of PostgreSQL.** A key between tables of tenants
  names the tenant column, or a row may refer to the row of another tenant, and `cascade` deletes rows that the session
  does not see.
- **The count of a `delete` does not have the rows of the cascade.**

Migrations add, remove, rename and change these keys, and `status` compares declared `on_delete:` rules (`ORM598`); see
[migrations](migrations.md#foreign-keys-without-a-navigation).

## Session Values And Policies

`session tenant_id: Uuid;` declares a value that a session holds, and `@policy(tenant_id == session::tenant_id)` in front
of an entity or a trait keeps each session to its own rows (`@postgres::policy` on PostgreSQL alone, without isolation on
SQLite). See [multi-tenancy](multi-tenancy.md), with what a policy does not protect.

## Collections

A collection is the other side of a reference: `posts: Set<Post>` of `User` holds the posts whose reference points to that user.
It has no column, and the generated entity has no member for it. A query reads it by naming it in a shape:

```goql
query users_with_posts() {
  from u in User
  select u { email, posts: { id, title } }
}
```

There are four kinds of collection.

| Kind | In a result | Order | Options |
| --- | --- | --- | --- |
| `Set<T>` | `IReadOnlySet<T>`, compared by key | none | `key`, `owner` |
| `List<T>` | `IReadOnlyList<T>` | the one of `order` or `index` | `order` or `index`, `start`, `owner` |
| `Bag<T>` | `IReadOnlyList<T>` | none | `owner` |
| `Map<K, V>` | `IReadOnlyDictionary<K, …>` | none | `key`, `owner` |

What is about the collection stands in parentheses after its type. A name there, without quotes, is a member of the element:

```goql
entity Invoice {
  id: Long @primary;
  lines: List<InvoiceLine>(order: [group_no desc, position]);
  discounts: Map<String, Discount>(key: code);
  notes: Set<Note>;
  marks: Bag<Mark>;
}

entity InvoiceLine { id: Long @primary; invoice: Invoice; group_no: Int; position: Int; description: String; }

@unique(invoice, code)
entity Discount { id: Long @primary; invoice: Invoice; code: String; amount: Decimal; }

entity Note { id: Long @primary; invoice: Invoice; text: String; }

entity Mark { id: Long @primary; invoice: Invoice; text: String; }
```

Nothing of the options is in the database, and no migration changes because of them. They are about reading, save that
[`index`](#list-with-an-index) also says what an `insert` writes. The
`@unique` that a `key` asks for is an ordinary constraint. An option that the collection does not take, one written twice,
a quoted name, and options on a member that is no collection do not build (`ORM300`).

`@order_by(…)` and `@key(…)`, which earlier versions wrote on the member, are `ORM105` with the new declaration,
and [`convert-annotations`](#from-the-earlier-syntax) rewrites them.

### Owner

A collection is read through the one reference of its element that points back. Without any it does not build (`ORM038`);
with several, `owner:` says which one (`ORM039`):

```goql
entity User {
  id: Uuid @primary;
  written: Set<Post>(owner: writer);
  edited: Set<Post>(owner: editor);
}

entity Post { id: Uuid @primary; title: String; writer: User; editor: User?; }
```

The name has to be a single reference of the element to the entity that has the collection (`ORM301`). An entity that
inherits a collection is that entity.

### Set

A `Set<T>` in a result is an `IReadOnlySet<T>` that compares its elements by their key, and by nothing else: two notes with
the same text are two elements. `Contains`, `SetEquals`, `IsSubsetOf` and the rest follow that comparison.

- The key is the primary key of the element, composite ones included, or the member that `key:` names. That member follows the
  rules of the key of a [`Map`](#map): required, a value member, unique for each owner (`ORM178` to `ORM180`). An element with
  neither cannot be in a `Set` (`ORM302`).
- A shape of a `Set` has to select every member of the key (`ORM303`), or the collection has to be a `Bag`. A reference in the
  key is selected by a shape that has the key of its target, such as `invoice: { id }`.
- The elements enumerate in the order they were read, which is not specified.
- The index that a search needs is built at the first one, so a result that is only enumerated costs what an array does, plus
  one object. Several threads may read a set at once.
- A database that was not created from the schema may lack the uniqueness. Two rows with one key are then both enumerated and
  counted in `Count`, while the set operations see one key.
- `System.Text.Json` writes a set as an array. It cannot read back an `IReadOnlySet<T>`.

### List

A `List<T>` has the order that `order` gives it: one or more members of the element, each ascending unless `desc` follows it.
Several go in brackets.

```goql
entity Invoice {
  id: Long @primary;
  lines: List<InvoiceLine>(order: [priority desc, position]);
}
```

- The key of the element ends the order, so two elements that agree in every member named still come in the same order on every
  read. An element without a primary key cannot be in a `List` (`ORM181`).
- A member is a value member of the element of any type but `Bool`, `Bytes`, `Json` and `JsonText` (`ORM176`). References are
  not members to order by.
- Values order as in a query's [`order by`](queries-and-mutations.md#order): a missing value first when ascending and last when
  descending, texts by the collation of the database.
- A shape does not have to select the members that order: the statement uses them all the same.
- A shape cannot give a collection an order of its own.
- A `List` has `order` or [`index`](#list-with-an-index), one of them (`ORM310`). Without either it is `ORM175`.

The database sorts the elements of each parent. Where the collection is large, an index over the reference and the members of
`order` can serve both the filter and the order; Goodb does not create it.

### List With An Index

`index` names a member of the element that keeps its position. `start` says the first position of an owner; it is 0 when not
written.

```goql
entity Invoice {
  id: Long @primary;
  lines: List<InvoiceLine>(index: position);
  notes: List<Note>(index: seq, start: 1);
}

entity InvoiceLine { id: Long @primary @generated; invoice: Invoice; position: Int; description: String; }

entity Note { id: Long @primary @generated; invoice: Invoice; seq: Short; text: String; }
```

A read orders the elements by the member, ascending, and then by the primary key.

**The member** is declared in the element, or inherited by it; it is never created. It is a required `Short`, `Int` or
`Long`, not part of the primary key, without `@default`, `@generated` or `@concurrency` (`ORM311`). `@column`, constraints
and the other annotations work on it as on any member.

**An `insert` of the element that leaves the member out gets the next position**: the highest of the owner plus 1, or `start`
for the first. The statement computes it, on both databases, so nothing is read first:

```sql
INSERT INTO "billing"."invoice_line" ("invoice_id", "description", "position")
VALUES ($1, $2, COALESCE((SELECT max("position") + 1 FROM "billing"."invoice_line" WHERE "invoice_id" = $1), 0))
```

```goql
mutation add_line(invoice: Long, description: String) {
  insert InvoiceLine l { l.invoice = invoice l.description = description }
  returning l.position
}
```

- An `insert` that assigns the position writes that value; it needs no `overwrite`.
- In an upsert, only the row that is inserted gets a position. The `update` block leaves the stored one unless it assigns it.
  A conflict target that includes the position, in an `insert` that leaves it out, does not build (`ORM314`).
- Where the reference to the owner is optional, the elements without an owner are one list of their own.
- The start must be a whole number that the type of the member holds (`ORM312`). A constraint of the member that refuses it
  is found by the database.

**Nothing else maintains the positions.** A gap stays a gap, and a `delete` or an `update` of one element changes no other.
To open room, shift the later elements yourself:

```goql
mutation open_room(invoice: Long, at: Int) {
  update InvoiceLine l
  where l.invoice.id == invoice && l.position >= at
  set { l.position = l.position + 1 }
}
```

A position does not have to be unique, and Goodb neither asks for a `@unique` nor creates one. Where you declare
`@unique(invoice, position)`, the statement above can fail on both databases, which check the constraint row by row.

**Two inserts at once may take the same position** on PostgreSQL: at the default isolation level neither sees the row of the
other. Both rows are kept, and the primary key decides which comes first. Where that matters, update the owner first, in the
same transaction, so that the second insert waits for the first:

```goql
# With a member 'changed_at: DateTime?' in Invoice.
mutation touch_invoice(id: Long) {
  update Invoice i
  where i.id == id
  set { i.changed_at = std::now() }
}
```

```csharp
await using var transaction = await session.BeginTransactionAsync();
await session.TouchInvoice(invoiceId);
await session.AddLine(invoiceId, "Consulting");
await transaction.CommitAsync();
```

With a `@unique(invoice, position)` the second insert fails instead. SQLite runs one writer at a time, so this does not arise.

**One member, one list.** An insert has to know which value to write, so `ORM313` refuses a list with `index` whose element
has no single reference to the owner (say which with [`owner`](#owner)), and two lists that fill one member of an element
through two references or with two starts.

**Limits.** Past the largest value of the type, PostgreSQL refuses the insert. SQLite holds no column to a range: a `Short` or
an `Int` is stored and fails when it is read, as with other computed values. There is no access by position, such as
`lines[2]`.

### Map

A `Map<K, V>` is looked up by the member that `key` names, and is an `IReadOnlyDictionary<K, …>` in the result:

```goql
query invoice_discounts(id: Long) {
  from i in Invoice
  where i.id == id
  select i { discounts: { amount } }
}
```

`invoice.Discounts["SPRING"].Amount` reads one. A shape that leaves `code` out, as here, has it as the key and not in the element.

- The member is a required value member of the element whose type is `K`; a custom scalar counts as its base (`ORM178`). `K` is
  any type a primary key takes: every value type but `Bytes`, `Json` and `JsonText` (`ORM180`).
- One owner cannot have two elements under one key, so a primary key or a `@unique` of the element has to be made of the member,
  the reference to the owner, or both (`ORM179`, which shows the `@unique` to write). It is the columns that count: one that
  a composite reference shares is a column of that reference.
- Texts are compared by .NET by ordinal. The order in which a dictionary is enumerated is not specified.
- A database that was not created from the schema may lack the constraint. Two rows with one key then make the read throw
  `ArgumentException`.
- A `Map` without `key` is `ORM177`.

### Bag

Through a reference a row cannot be twice in a collection, so a `Bag<T>` holds what a `Set<T>` holds. It is a list without an
order: it compares nothing and asks for no key.

## Collections Of Values

A collection whose element is a value, not an entity, is **one column of the table of its owner**:

```goql
entity Product {
  id: Long @primary;
  tags: Set<String>;
  images: List<String> @column("image_urls");
  titles: Map<String, String>;
}
```

| | PostgreSQL | SQLite | In C# |
| --- | --- | --- | --- |
| `Set<V>` | array (`text[]`) | JSON text | `IReadOnlySet<V>`, compared by value (texts by ordinal) |
| `List<V>`, `Bag<V>` | array | JSON text | `IReadOnlyList<V>`, in the order of the array |
| `Map<K, V>` | `jsonb` | JSON text | `IReadOnlyDictionary<K, V>` |

The member is in the entity and in every shape that takes it. The column is `NOT NULL` and its default in the database is the
empty collection, so adding the member to a table with rows needs no value.

**The order of a `Map`.** The order of its entries is not kept: PostgreSQL gives them in the order of its own that `jsonb`
has, SQLite in the order they were inserted. Do not depend on either; sort the entries in C# where the order matters.

**Types.** An element or a value of a `Map` is a `String`, `Char`, `Byte`, `Short`, `Int`, `Long`, `Decimal`, `Bool`, `Uuid`,
`DateTime`, `LocalDateTime`, `Date` or `Time`, an alias of one, or a scalar without constraints over one. A key of a `Map` is any
of these but `Decimal`, because `1.5` and `1.50` are one key in C# and two in JSON. `Float`, `Double`, `Bytes`, `Json`
and `JsonText` are refused (`ORM330`).

**What a column cannot say.** Neither database checks the items of a column. So a scalar with constraints is not an element
(`ORM331`), and the member takes no `@primary`, `@unique`, `@concurrency`, `@generated`, `@default` or constraint (`ORM332`);
`@column` works. An optional element or collection does not exist yet (`ORM333`), and neither do the options `key`, `order`,
`index` and `owner`, which say nothing about values (`ORM300`); those of a [table of its own](#collections-with-a-table-of-their-own)
are written with `table`.

**When not to use one.** Use an entity with a table of its own when:

- the collection can grow large: every change writes the whole column again, and SQLite reads it whole to search it;
- an item refers to a row: there is no foreign key;
- an item has a rule, such as a length, a range or being unique among the rows: there is no constraint;
- you need to sort, group or join by the items.

**Texts.** PostgreSQL refuses a text with `\u0000`, here as in a column of its own. In a collection of values, half of
a surrogate pair fails on both databases; in a column of its own, SQLite stores U+FFFD in its place.

### Read From An Entity

Values that have a table of their own, as an entity, are also a collection of values of their owner. `from:` names the entity
and `value:` its member that is the value:

```goql
entity Product {
  id: Long @primary;
  emails: Set<String>(from: Contact, value: address);
  history: List<String>(from: Contact, value: address, order: [position]);
  titles: Map<String, String>(from: ProductTitle, key: locale, value: text);
}

entity Contact { id: Long @primary; product: Product; address: String; position: Int; }

@unique(product, locale)
entity ProductTitle { id: Long @primary; product: Product; locale: String; text: String; }
```

- The table is the one of the entity. The product has **no column** for the collection, and adding or removing such a member
  changes nothing in the database, so no migration is written for it.
- The collection **only reads**. A statement that writes it does not build (`ORM408`): insert, update and delete the rows of
  the entity instead.
- The names in the parentheses are members of the entity, without quotes. `value:` is a required value member of the type the
  collection declares (`ORM407`). `owner:` is there when the entity has several references back, as for a
  [collection of entities](#owner).
- A `Set` takes repeats out in the database. A `Bag` and a `List` keep them.
- A `List` takes `order:` or `index:`, and a `Map` takes `key:`, with the rules they have for
  [entities](#collections): the key is unique for each owner (`ORM179`).
- In C# the types are the ones of the table above, empty when there is no row, never null.

## Collections With A Table Of Their Own

`table:` gives a collection of values a table that the collection declares, with one row for each item. A `record` says the
members of an item that is more than one value:

```goql
record Address {
  street: String @max_length(40);
  number: Int;
  zip: String? @column("zip_code");
}

entity Customer {
  id: Long @primary;
  titles: Map<String, String>(table: "customer_titles", owner: "cust_ref", key: "locale", value: "text");
  addresses: List<Address>(table: "customer_addresses", index: "seq");
}
```

In the parentheses, a name **in quotes** is a name in the database and a name without quotes is a member of an entity. With
`table:` all of them are in quotes.

| Option | Names | For | Default |
| --- | --- | --- | --- |
| `table` | the table | all | required |
| `schema` | its database schema | all | that of the module |
| `owner` | the column of the key of the owner | all, when the key has one column | `<owner>_id`, one for each column of the key |
| `key` | the column of the key | `Map` | `key` |
| `index` | the column of the position | `List` | `position` |
| `value` | the column of the value | values | `value` |

The primary key of the table is the owner and then the key (`Map`), the position (`List`) or the value (`Set`). A `Bag` has
nothing that tells two equal items apart, so it takes no table (`ORM411`). The foreign key to the owner is `ON DELETE CASCADE`:
deleting the owner deletes its items. On SQLite, which has no schemas, the table is named by `table` alone.

**Items.** An item is a value that a [collection of values](#collections-of-values) takes, or a `record` in a `List` or a
`Map`. A scalar with constraints is refused (`ORM331`), an entity is not there yet (`ORM412`), and the owner needs a primary
key (`ORM415`). The reference of an item to its owner is named after the owner, so it cannot be the name that the key,
the position, the value or a member of the `record` has (`ORM416`): an entity `Position` cannot own a `List` with a table.

**Generated names.** The class that creates the table is named after the owner and the member (`Product_tagsTableBinding`).
Two that would be generated under one name, as `Product.tags_old` and `Product_tags.old`, or members that differ in case
alone, are refused (`ORM548`): rename one.

**`record`.** A record belongs to its module, over all its files, and its name is one in it (`ORM131`), and none of a value type.
`record Name extending Trait, … { … }` takes the members of a `trait` of the same file, as an entity does. A member is a
value (a value type, a scalar or an alias), or a reference to an entity with a composite key (resolved in its module over
all its files, then in the project, with `module.Name` where needed, `ORM043`), which is that key; it takes the annotations of values
that those of an entity take (`@column`, `@max_length`, `@check`, `?`), and not `@primary`, `@unique`, `@generated`,
`@concurrency`, `@default`, another reference, a collection or another `record` (`ORM413`). In C# it is a
`sealed partial record` (`public`, or as `GoodbAccessibility` says) with a constructor in the order of its members. A mutation takes it as a
[parameter](queries-and-mutations.md#records-as-parameters).

As an item of a collection with `table:`, a record holds values only and at most 63 of them, and is not for a `Set`
(`ORM414`). `@column` and the constraints apply there, where it is stored. A `JsonText` member is kept as it is written and
never compared, so an item that has one is not removed with `-=` nor sought with `Contains`.

**Reading.** Like a collection of entities, it is not a member of the entity class: a shape takes it, as
`select c { id, titles, addresses }`, and it comes in the same round trip. A `List` comes in the order of its positions. A
`List` or `Map` of a `record` takes a shape of its members too, `addresses: { street, zip }`.
[Writing and searching](queries-and-mutations.md#collections-with-a-table-of-their-own) are as for a column.

**The columns that the table has for itself.** An item of a `record` is read with its members and with two or three names
that the table adds, which a query uses wherever it can name a member of the item (`Any`, `All`, and a shape of the items):

| Name | What it is | In |
| --- | --- | --- |
| `position` | the position in a `List`, whatever `index:` calls its column | `List` |
| `key` | the key, whatever `key:` calls its column | `Map` |
| the owner entity, in lower camel case (`customer`) | the reference back to the owner, with `.id` or the members of its key | all |

```goql
query customers_first_street(street: String) {
  from c in Customer
  where c.addresses.Any(x => x.position == 0 && x.street == street)
  select c { id, addresses: { street, position, customer: { id } } }
}
```

`position` is an **order**, not an index from 0: `-=` leaves gaps, so the first item of a list need not be at 0. A mutation
writes none of these names. A collection of plain values has no member to name: `x` is the value itself.

**Across modules.** A collection that an entity inherits from an abstract entity of another module is in the heir's module.
A `record` is used by the collections of every file of its module, and a unit of another module takes it as a parameter, written with
its module (`List<freight_base.Mark>`) where the name alone could mean something else. An
[external entity](existing-databases.md) takes no collection with `table:` (`ORM410`), since Goodb creates nothing for it:
declare that table as an external entity of its own.

**Beside column types and C# types.** A scalar with `@csharp` (`ORM396`) or `@postgres::column_type` (`ORM393`) is no
element and no key of such a collection; the members of a `record` take both, and so may the key of the owner.

**Under a policy.** When the owner has a [policy](#session-values-and-policies), each of its collection tables has one of its
own, `<table>_policy`, which reaches a row only where the row of its owner is, for reads and writes. So SQL of your own
cannot reach the items of an owner that the session does not see. Migrations write it with the policy of the owner. A
role that the policies hold needs `GRANT`s on these tables as on that of the owner. On SQLite, which does not isolate, a
`@policy` of the owner refuses these tables as it does that of the owner.

An entity with a policy for one command (`for:`) takes no collection with `table:` (`ORM552`): a role that may only read the
owners could write their items. Leave `for:` out, keep the collection in a column (without `table:`), or declare the items
as an entity with policies of its own.

## Functions Of The Database

A schema declares a function that the database has, at the level of a module, and every file of the module can
[call it](queries-and-mutations.md#functions-of-the-database):

```goql
module app;

function unaccent(value: String): String = "public.unaccent";
function similarity(left: String, right: String?): Double? = postgres::"public.similarity", sqlite::"similarity";
```

The text is the name in the database, `name` or `schema.name`, with its case. Each part is written **quoted, as an
identifier**: nothing of it is SQL.

- A parameter is a value type, with `?` where it takes null, or a `Set`, `List`, `Bag` or `Map` of values. The result is a
  value type, with `?` when it may be null. **The build believes the declaration**: it cannot ask the database. A result
  declared without `?` that is null fails when the row is read.
- On PostgreSQL an argument that is not a parameter is cast to the declared type. Declare the type that the column has: over
  one that differs, such as `citext` declared as `String`, the value is converted before the call.
- One name without a database serves both. SQLite has no schemas, so `"schema.name"` is a name for PostgreSQL alone.
- `postgres::"…", sqlite::"…"` gives a name for each database named. A unit that calls a function with no name for the
  database of its session throws `NotSupportedException` before any statement runs.
- A function cannot take the name of another function, `alias` or unit of its module (`ORM371`), and no row, `let`, lambda
  or parameter of the module's units can take its name.

`nullif`, `coalesce` and `greatest` (like `least`) are syntax of PostgreSQL and no functions of it: a name is written quoted,
so a declaration of one of them builds and fails when a unit that calls it runs there. GoodbQL writes `coalesce` as `??`.

### Column Types Of A Function

On PostgreSQL an argument that is not a parameter is cast to the declared type, so a `daterange` column of a `String`
member would reach `upper_inf` as `text`, which has no such function. A parameter and the result take
[`@postgres::column_type`](#column-types), after the type and its `?`:

```goql
function is_open(period: String @postgres::column_type("daterange")): Bool = postgres::"pg_catalog.upper_inf";
function hull(one: String @postgres::column_type("daterange"), other: String @postgres::column_type("daterange")):
  String @postgres::column_type("daterange") = postgres::"pg_catalog.range_merge";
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
module app;

postgres::extension unaccent @schema("public");

function unaccent(value: String): String = "public.unaccent";
```

One that no extension brings is created by a migration, in a `sql` block of [`migration create`](migrations.md)'s file or of
one written by hand:

```
postgres::sql {
  CREATE FUNCTION public.initials(value text) RETURNS text LANGUAGE sql IMMUTABLE AS $$ SELECT left(value, 1) $$;
}
```

A function that is not there is an error of the database, and the exception of the provider reaches the caller as it is.
[`migration status`](migrations.md#functions-that-are-missing) says which declared functions the database does not have.

## Extensions Of PostgreSQL

A schema declares the extensions that its database needs, at the level of a module:

```goql
module app;

postgres::extension unaccent @schema("public");
postgres::extension "uuid-ossp";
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

## Current Sample

```goql
module app;

entity User {
  id: Uuid @primary;
  email: String;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  version: Int @concurrency;
}

entity Post {
  id: Uuid @primary;
  title: String;
  author: User;
}
```

These are the entities of `samples/Goodb.Sample.Quickstart/schema/app.goql`.
