# Schema Basics

How `.goql` files are structured: modules, entities, members, built-in value types, primary keys, concurrency tokens, and schema-filled defaults.

## Module

```goql
module app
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
collection, `extending`, `alias Name = module.Type`, the type of a parameter, `from x in module.Entity`, `join`,
`insert`, `update` and `delete`.

<!-- example:goql schema/season.goql
module kitchen;

entity Season {
  id: Uuid @primary;
}
-->
<!-- example:goql schema/platform.goql
module platform;

external entity Operator {
  id: Uuid @primary;
}
-->
```goql
module kitchen

entity Menu {
  id: Uuid @primary
  season: Season                 # an entity of another file, found by its name
  operator: platform.Operator    # the module is written only where it says more
}
```

In `from x in c.orders`, `c` is the alias of a row before it is a module. A unit with an alias of the name of a module that
it also writes as a module is `ORM434`: rename the alias. A function has no lookup over the project: one of another module
is always written `module.name(…)`.

References between modules make foreign keys between their schemas on PostgreSQL; on SQLite the tables are
`"module.table"`. Modules may refer to each other.

## Entity

A module declares an entity once, over all its files (`ORM013`); an `abstract entity` is the exception, since every file
that extends it declares it, as it does a `trait`.

An `abstract entity` has no table, so no reference or collection targets one (`ORM096`).

<!-- example:goql
entity Post {
  id: Uuid @primary;
  author: User;
}
-->
```goql
entity User {
  id: Uuid @primary
  email: String @unique
  created_at: DateTime
  bio: String?
  posts: Set<Post>
  version: Int @concurrency
}
```

Entity names are PascalCase. Member names are snake_case in GoodbQL and become PascalCase members in generated C#.

## Member Syntax

A member is a name, a type and, optionally, annotations:

```goql
entity Account {
  id: Uuid @primary
  email: String @unique @max_length(200)
  nickname: String?
}
```

A member is required unless `?` follows its type. A required value is `required` in C#; an optional one is nullable.

### Line Ends, Semicolons, And Commas

A **new line** ends each item in `.goql` and `.goml` files: top-level declarations, entity and record members, rules inside `rules { … }`, `let` clauses, assignments in `insert`/`set`/`else update`, fields in `select`/`returning`/shapes, and migration statements.

- Write `;` only between two items on the same line (`entity E { id: Int @primary; name: String }`). Two items on one line without `;` are refused (`ORM655`). The clauses of a query need no `;` between them (`from e in Item let n = e.id where n > 0 select e`), save two `let` on one line. A trailing `;` at the end of a line is still accepted so existing applied migrations keep their hash, though new code omits it.
- Write `,` only in lists — inside `( … )`, `[ … ]`, `order by a, b`, `matched by a, b`, or `extending A, B`. A comma between items inside `{ … }` is refused (`ORM656`).
- Inside `( … )` and `[ … ]`, a new line does not end the item. Outside them, an item continues onto the next line when the line ends with an operator (`=`, `+`, `&&`, `??`, `?`, `:`, `.`, `?.`, …) or when the next line starts with a binary operator, `.`/`?.`, `?`, `:`, `by (`, or (for entity members) `@`.
- For top-level declarations without a body (`module`, `scalar`, `session`, `function`, `postgres::extension`), annotations belong on the same line; an `@` on the next line belongs to the declaration below (`@table("…")` before `entity`).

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

## Sizes Of Types

`String(n)` and `Decimal(p, s)` say the size of the column. `@max_length`, `@length` and `@min` are rules over the values
(a `CHECK`), not the size.

```goql
scalar Code extending String(8)

entity Product {
  id: Uuid @primary
  name: String(120)
  price: Decimal(18, 2) @min(0)
  secret: String(200) @min_length(12)
  code: Code
}
```

| GoodbQL | PostgreSQL | SQLite |
| --- | --- | --- |
| `String` | `text` | `TEXT` |
| `String(n)`, `n` from 1 to 10485760 | `varchar(n)` | `TEXT` and a `CHECK` on the length |
| `Decimal` | `numeric` | as before |
| `Decimal(p, s)`, `p` from 1 to 28, `s` from 0 to `p` | `numeric(p, s)` | a `CHECK` on the largest value |

A size stands on a member, of an entity or of a `record`, on the base of a `scalar` and in an `alias`. The C# type does not change, and two sizes of one
type compare and are assigned as before. Nothing else takes a size (`ORM569`), `Decimal(p)` and a number out of range are
`ORM568`, and a rule that the size makes useless or impossible (`String(8) @max_length(8)`, `String(8) @min_length(9)`,
a `@default` that does not fit) is `ORM570`. A composite reference that shares a column with its owner needs one size on
both (`ORM394`).

**What the database refuses.** A text longer than `n`, and a number with more digits before the point than the column
holds. PostgreSQL drops the spaces that a `varchar(n)` has beyond its end, without an error.

**Decimals that would be rounded.** PostgreSQL rounds in silence what is written to `numeric(p, s)`. A value of C# that
may reach such a column, and has more decimals than it holds (zeros at the end do not count), is refused in C#
(`ArgumentException`), with the member and the size and not the value. So is, in an `insert` or an `update`:

- a parameter, alone, in a branch of `? :`, or on either side of `??` and `??=`;
- a member of a `record`, whether it is a parameter, an item of a list or an item of a collection;
- a session value (`session.x`), assigned or taken by `@default(session.x)`;
- the value of a `with` binding.

It does not matter which branch or side the database would take: a parameter may be refused although it would not be
used. What the caller and the session give is looked at before anything is sent. The value of a `with` binding is known
only after its statement ran, and is looked at before the statement that sends it: the transaction of the session is then
not to be committed, and without a transaction what already ran stays. A value written in a unit is told at the build
(`p.price = 1.239` is `ORM570`). What SQL computes (`set { p.price = p.price * p.rate }`) is rounded by PostgreSQL. A
filter is never rounded: `price == 1.239` over `numeric(18, 2)` finds no row.

## Comments

`#` and `//` each begin a comment that runs to the end of the line, and `/*` begins one that runs to the next `*/`, as
in C#: it may span lines, and it does not nest. A comment may stand wherever a space may, in schemas, queries and
mutations. Inside a text these marks are part of the text, so `@default("https://example.com/#top")` keeps both. A `/*`
that is not closed is an error. There is no other comment: `--` is two minus signs.

```goql
# A comment on a line of its own.
entity Link {            // after a brace
  id: Uuid @primary     # after a member
  url: String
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

## Primary Keys And Concurrency

<!-- example:name account -->
```goql
entity Account {
  id: Uuid @primary
  balance: Decimal
  version: Int @concurrency
}
```

The primary member is the entity identity. An entity has one primary key. A key of one member is written on that member,
and `primary(code)` in the `rules` block for a member that the entity itself declares is refused (`ORM623`). A key of
several members is declared in that block, `primary(order, line)`; see [composite
keys](references-and-collections.md#references-to-a-composite-key). A second primary key is a build error (`ORM036`).

A `@concurrency` member is a number that is not optional and no part of the key (`ORM030`, `ORM157`). Goodb writes 0 at
the insert and adds 1 in every `update` of the entity, in the same statement, so no command assigns it (`ORM158`). Goodb
does not add a condition: the mutation says which version it expects, and a result of zero rows, or `null` with
`returning`, means that someone else changed the row first.

<!-- example:uses account -->
```goql
mutation set_balance(id: Uuid, version: Int, balance: Decimal) {
  update Account a
  where a.id == id && a.version == version
  set { a.balance = balance }
  returning one a.version
}
```

A `Byte` version stops at 255, where the update is an error of the database. A `Short` stops at 32767 in the same way on
PostgreSQL; SQLite stores the number, and reading it fails. A `Float` no longer counts past 2^24, nor a `Double` past
2^53. Use `Int` or `Long`.

## Values That The Database Or The Schema Fills

```goql
entity Order {
  id: Long @primary @generated
  created_at: DateTime @default(now())
  status: String @default("open")
  total: Decimal
}
```

`@generated` stands on a `Short`, `Int` or `Long` member that alone is the primary key. The column is
`GENERATED ALWAYS AS IDENTITY` on PostgreSQL and `INTEGER PRIMARY KEY AUTOINCREMENT` on SQLite. Over a table that exists,
a `serial` column and either kind of identity work, `overwrite` included. A migration creates such a column with a new
table; for a member that gains or loses `@generated` in an existing table, `create` writes a `declare` with a `todo`, and
you write the SQL. A `Uuid`
key and a value from a trigger are not supported. A column that the database computes is a
[computed member with `@stored`](types-and-constraints.md#a-computed-member-that-the-table-keeps).

`@default(value)` takes a literal of the type of the member, checked as the values of `@min` and `@one_of` are,
`now()` for a `DateTime`, or a [function of the database](#a-default-that-a-function-gives). The member of the [`index`](references-and-collections.md#list-with-an-index) of a `List` is filled too, by the next
position. An insert that leaves the member out leaves the column out, and the `DEFAULT` of the table fills it. The DDL and the
migrations give it to the column, so a required member with a default can be added to a table that has rows. A table that
Goodb did not make [has to have it](existing-databases.md#defaults-that-the-table-has-to-have). In a
JSON default each quote is written `\"`: `@default("{\"a\": \"b\"}")`.

A key has no default, with two exceptions. A member of a key of **several** members may take a
[session value](multi-tenancy.md#the-tenant-in-the-key), `@default(session.tenant_id)`, and the only member of a key may
take a [function](#a-default-that-a-function-gives), since each row gets another value. A literal or `now()` on a key,
a session value on a key of one member, and a function on a part of a key of several, are `ORM156`. A reference takes no
`@default`.

### A Default That A Function Gives

```goql
module app

function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7"
function next_code(prefix: String): String = "public.next_code"

entity Product {
  id: Uuid @primary @default(uuidv7())
  code: String @default(next_code("P"))
}
```

`@default` calls a [function](custom-types-and-database-features.md#functions-of-the-database) that the module where it is written declares, or one of
another module, written with its name: `@default(platform.uuidv7())`. Goodb has no function of its own here: who reads
the schema sees that the database has it.

A trait or an `abstract entity` brings its defaults to whatever extends it, and each goes on calling the function of the
module that declares it. The module that extends it declares nothing, and a function of the same name there changes
nothing:

```goql
module platform

function new_id(): Uuid = postgres::"pg_catalog.uuidv7"

trait Identified { id: Uuid @primary @default(new_id()) }
```

In another module, `entity Menu extending platform.Identified { name: String }` is all there is to write: the `id` of a
`Menu` is filled by `platform.new_id()`.

`platform::new_id()` is `ORM156`: a module takes a `.`.

- The arguments are literals alone: a text, a number, `true` or `false`. A member of the row, a session value or another
  call is `ORM525`.
- The result has the type of the member, and one declared with `?` needs an optional member (`ORM156`).
- An `insert` that leaves the member out leaves the column to the table, which calls the function once for each row. `returning`
  gives the value that was written, and a `with` binding holds it. Assign the member to write your own value: no `overwrite` is needed, as
  the member is not `@generated`.
- The column has the call as its `DEFAULT`, so a row that another program inserts gets a value too. On SQLite a key of one whole
  number is the number of the row, and its `DEFAULT` is never read: there the `insert` of Goodb writes the call.
- A `matched by` over a key that is such a member, which the insert does not assign, can meet no row (`ORM526`). Over
  a `@unique` member it is accepted: a function such as the user of the session gives the same value to several rows.
- A [shared part](references-and-collections.md#references-that-share-members-of-the-owner) of a key that a function fills is compared by calling the
  function again, so a function that gives another value each time cannot fill one: assign it.

On SQLite the function is one that the application registers on each connection (`ConfigureConnection` of
`SqliteOptions`), or one of SQLite itself. The column has the default, so:

- a program that inserts without the function registered fails with `no such function` (reads and updates still work),
  and so does `goodb migration apply` when it has to give a value to rows that are there;
- `PRAGMA trusted_schema=off` refuses a function of the application in a default;
- register a function that gives a new value without `isDeterministic`, or SQLite calls it once for many rows;
- a `Uuid` is a text in upper case in SQLite: a function that gives one returns `id.ToString("D").ToUpperInvariant()`.

A function with no name for SQLite is left out of the SQLite column, and a unit that would call it throws
`NotSupportedException`, as a [call](custom-types-and-database-features.md#functions-of-the-database) does.

#### A UUID Of Version 7

Keys of version 7 are ordered by time, which keeps an index compact. There are two ways to have one:

- **from the database**, with `function uuidv7(): Uuid = postgres::"pg_catalog.uuidv7"` and `@default(uuidv7())`
  (PostgreSQL 18; on an older one, `gen_random_uuid()` gives version 4);
- **from the application**, with no default, passing `Guid.CreateVersion7()` to the mutation. This works on every
  database.

```csharp
await session.AddProduct(Guid.CreateVersion7(), "chair");
```

Who may assign what, `overwrite`, and upsert are in
[queries and mutations](mutations.md#values-the-schema-fills). The entity stays as it was: a `@generated`
member is `required` in C#, because an entity is what a query returns.

A unique constraint over several members is written on the entity. It may name a single reference, which stands for its foreign key:

<!-- example:goql
entity Warehouse {
  id: Int @primary;
}
-->
```goql
entity Shelf {
  id: Int @primary
  warehouse: Warehouse
  code: String

  rules {
    unique(warehouse, code)
  }
}
```

The primary key and each unique constraint are the keys an [upsert](mutations.md#upsert-matched-by--else) can name in `matched by`.

## Session Values And Policies

`session tenant_id: Uuid` declares a value that a session holds, and `policy(tenant_id == session.tenant_id)` in the
`rules` block of an entity or a trait keeps each session to its own rows (`postgres::policy` on PostgreSQL alone,
without isolation on SQLite; a project of SQLite alone does not build with `policy`, `ORM696`). See
[multi-tenancy](multi-tenancy.md), with what a policy does not protect.

## Current Sample

```goql
module app

entity User {
  id: Uuid @primary
  email: String
  created_at: DateTime
  bio: String?
  posts: Set<Post>
  version: Int @concurrency
}

entity Post {
  id: Uuid @primary
  title: String
  author: User
}
```

Together, these entities show a complete module with references, collections, optional values, and a concurrency token.
