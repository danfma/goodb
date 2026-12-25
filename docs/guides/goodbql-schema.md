# GoodbQL Schema Guide

GoodbQL schema files use the `.goql` extension. They describe modules, entities, scalar members, references, relationship collections, primary keys, and concurrency members.

## Module

```dql
module app;
```

A module maps to a database schema and contributes to the generated namespace. With a root namespace and schema folder, generated code uses a PascalCase namespace path.

### Same Names In Several Modules

Two modules may declare entities of the same name. A name then means the entity of the module that uses it:

- A query, a mutation and each of its `with` bindings read the entity of their file's `module`.
- A reference points to the entity of its own module. A reference reaches only entities declared in the same file (`ORM002`).
- A unit whose module has no entity of that name gets the entity of the one module that declares it. When several do, the build
  fails (`ORM043`) and names them: write the unit in the module whose entity it means.

## Entity

A module declares an entity once, over all its files (`ORM013`); an `abstract entity` is the exception, since every file
that extends it declares it.

```dql
entity User {
  @primary id: Uuid;
  @unique email: String;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  @concurrency version: Int;
}
```

Entity names are PascalCase. Member names are snake_case in GoodbQL and become PascalCase members in generated C#.

## Annotations

An annotation is `@name` or `@name(arguments)`, written **before** what it describes: `module`, `scalar`, `entity`,
`abstract entity` or a member. A member and a scalar end in `;` and have no block.

```dql
@min(0)
scalar Money extending Decimal;

@table("tb_invoices")
@unique(customer, number)
@check(issued_at <= due_at, name: "invoice_dates")
entity Invoice {
  @primary id: Long;
  number: Int;
  issued_at: Date;
  due_at: Date;
  @column("customer_ref") customer: Customer;
  total: Money;
}

@primary(invoice, position)
entity InvoiceLine { invoice: Invoice; position: Int; description: String; }
```

| Annotation | Before | Says |
| --- | --- | --- |
| `@primary` | a member or scalar; an entity, with members | Primary key |
| `@concurrency` | a member or scalar | Optimistic concurrency token |
| `@unique` | a member or scalar; an entity, with members | No two rows alike |
| `@check(expression)` | a member, scalar or entity | A condition each row meets |
| `@one_of(a, b, …)` | a member or scalar | One of these values |
| `@min(n)`, `@max(n)`, `@range(min, max)` | a member or scalar | Bounds, included |
| `@min_exclusive(n)`, `@max_exclusive(n)` | a member or scalar | Bounds, left out |
| `@min_length(n)`, `@max_length(n)`, `@length(n)` | a member or scalar | Length of a text |
| `@regex("…")` | a member or scalar | A pattern (PostgreSQL) |
| `@column("…")` | a member or a to-one reference | The name of its column |
| `@table("…")`, `@table("…", schema: "…")`, `@table(schema: "…")` | an entity | The name of its table and schema |
| `@schema("…")` | `module` | The database schema of its tables |

- Over a member or a scalar, an annotation is about it and names no member. Over an entity, `@primary`, `@unique` and
  `@check` say which members. Those names are identifiers, and each is checked (`ORM031`).
- Every constraint takes `name: "…"`, the name of the constraint in the database. Named arguments come last.
- Constraints and `@column` of an abstract entity are inherited, and so are the constraints of a custom scalar.
  `@table` is not: an abstract entity has no table.
- A composite primary key may name required references, along with other members. It has no foreign key referring to it
  and no identity equality. A key of one reference is not supported.
- Only `@check`, and `@unique` over an entity, may be written twice on one declaration.
- A `query`, a `mutation` and a `group` have no annotation yet.

Errors: `ORM036` an annotation where it has no meaning, `ORM106` an unknown one, `ORM107` a repeated one, `ORM108` one
with nothing after it, `ORM109` wrong arguments.

### From The Earlier Syntax

Earlier versions wrote constraints and database names in three places. Those forms no longer build: each is one `ORM105`
that shows the new text. To rewrite files (`.goql`, GoodbQL in C# strings, and Markdown code blocks), run from a
checkout of this repository:

```bash
dotnet run tooling/convert-annotations/convert-annotations.cs -- <file or directory> …
```

It keeps comments and blank lines, and lists what it could not convert.

| Earlier | Now |
| --- | --- |
| `id: Uuid { constraint primary; }` | `@primary id: Uuid;` |
| `name: String { constraint unique as user_name; }` | `@unique(name: "user_name") name: String;` |
| `age: Int { constraint range(min = 0, max = 130); }` | `@range(0, 130) age: Int;` |
| `email: String { annotation column("mail"); }` | `@column("mail") email: String;` |
| `scalar Code extending String { constraint max_length(3); }` | `@max_length(3) scalar Code extending String;` |
| `entity E { … constraint unique on (a, b); }` | `@unique(a, b) entity E { … }` |
| `entity E { … constraint check (a < b) as ordered; }` | `@check(a < b, name: "ordered") entity E { … }` |
| `entity E db("legacy", "tb_e") { … }` | `@table("tb_e", schema: "legacy") entity E { … }` |
| `module sales db("public");` | `@schema("public") module sales;` |

## Database Names

A module is a database schema, an entity a table and a member a column. The names are the `snake_case` of the GoodbQL ones
(see [naming](naming-and-generated-code.md)).

- `@table("…")` before an entity names its table, as written: `@table("recent_posts") entity RecentPost { … }`.
- `@column("…")` before a member names its column, as written:
  `@column("email_address") email: String;`, or on a single reference
  `@column("author_ref") writer: User;`, where no `_id` is added. Without it the column of a reference is
  `<reference>_id`. The C# member is `WriterId` either way. A collection has no column, so an annotation there is a build
  error (`ORM036`), and so are two members that come to one column (`ORM013`), ignoring the case of ASCII letters as SQLite
  does.

Changing the name of a column that a migration already recorded is, to `migration create`, one column dropped and another
added, which loses the values of the column: `apply` refuses it without `--allow-destructive`.

A `@unique(…)` or `@check(…)` of an entity names a reference by its member name, such as
`@unique(writer, title)`, and it stands for its column, whatever that is called.

On PostgreSQL the table is in the schema of its module: `"app"."user"`, or `"app"."recent_posts"`. On SQLite `@table("…")` is the
whole name of the table: `"recent_posts"`.

The schema can be named as well, as written: `@schema("public") module sales;` for the tables of the module, and
`@table("tb_customers", schema: "legacy")` for one table. The C# namespace still comes from the module
name. See [existing databases](existing-databases.md#schemas). To `migration create`, a table that changes schema is one
table dropped and another created.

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
PostgreSQL would keep apart.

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

A migration written by an earlier version does not record which names came from `@table("…")`, so `dry-run --provider sqlite`
prints it with `{module}.{entity}` for those too. Adding `@table("…")` with the name an entity already had changes nothing on
PostgreSQL and no migration is created for it: on SQLite, rename the table yourself.

## Member Syntax

Members use:

```dql
name: TypeExpr;
```

By default, value members are required. Add `?` to mark an optional value:

```dql
bio: String?;
```

The sample schema uses scalar types such as `Uuid`, `String`, `DateTime`, and `Int`.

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

- **Constraints.** A `check` that compares a `DateTime` with a literal now generates another expression, so the next
  `migration create` replaces that constraint. A table that already exists keeps the old one until then.

## LocalDateTime

A `LocalDateTime` is **what a clock on the wall shows**, without a zone: an appointment at 09:00 stays at 09:00, wherever it
is read. It is a `System.DateTime` in C#.

```dql
entity Appointment {
  @primary id: Uuid;
  @min("2000-01-01T00:00:00") starts: LocalDateTime;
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
| `std::now()` | Yes | No (`ORM049`) |
| Literal | `"2024-01-31T13:45:00Z"` (`ORM046`) | `"2024-01-31T13:45:00"` (`ORM050`) |

- **Writing.** A `Utc` or `Local` value throws `ArgumentException` before anything is sent, since storing it would drop its zone.
  Convert it to the zone you mean, then use `DateTime.SpecifyKind(value, DateTimeKind.Unspecified)`. `new DateTime(2024, 1, 31, 9, 0, 0)`
  is already `Unspecified`.
- **Mixing** the two types in a filter, an assignment or a `check` is a build error (`ORM048`; `ORM044` through a `with` binding).
- **Precision.** Microseconds, as for `DateTime`. On SQLite the text is `yyyy-MM-dd HH:mm:ss.ffffff`, so it sorts by time.
- **Changing** a member from one type to the other is reported by `migration create`. The values are not converted for you:
  only the application knows which zone they are in.

## Decimal

A `Decimal` compares, sorts and is unique by its numeric value on both databases, with all the digits of `decimal`.

- **Storage.** `numeric` on PostgreSQL; `TEXT` on SQLite, because SQLite has no exact decimal type.
- **The SQLite collation.** Goodb compares that text with a collation of its own, `goodb_decimal`, which it registers on every
  connection it opens. The column is declared with it, and every filter and `order by` on a `Decimal` names it. Comparing
  is several times slower than on an integer; an index (from `primary` or `unique`) serves equality and range filters.
- **Literals** are read as `decimal`, never as `double`. A literal that `decimal` cannot hold is a build error (`ORM047`).
- **Arithmetic in a `check`** is not part of this guarantee: SQLite computes `total - spent` as a `double`, and compares
  it as one.
- **Other tools** can open the file and read the rows, but cannot evaluate an expression, an index or a constraint that names
  the collation: a `where` or `order by` on the column, and a write to a table that has an index or a check on it, fail with
  `no such collation sequence: goodb_decimal`.
- **Text that is not a number**, written by another tool, sorts after every number, by its bytes. Reading such a row fails.
- **Tables created by earlier versions** have the column without the collation. Filters and `order by` are numeric all the same,
  because they name it, but those tables keep their old indexes and constraints, which compare text: a filter cannot use the
  index, a `check` with a bound may accept or reject the wrong values, and `1` and `1.0` can be told apart by `unique` if
  another tool wrote them. `EnsureCreated` does not change a table that exists. To get the new definition, create the table
  again and copy its rows, with the collation registered on the connection that does it.

## Assigned Values

What a mutation assigns to a member is checked when the project is built, and a literal is turned into a C# value of the
member's type, so both databases receive the same thing:

| Member | Literal |
| --- | --- |
| `String` | `"text"` |
| `Char` | `"x"`, one character |
| `Byte`, `Short`, `Int`, `Long` | `42`, within the range of the type |
| `Float`, `Double` | `1.5` |
| `Decimal` | `1.5`, or `"-1.5"` in quotes |
| `Uuid` | `"0f8fad5b-d9cb-469f-a165-70867728950e"` |
| `DateTime` | `"2024-01-31T13:45:00Z"`, with its offset |
| `LocalDateTime` | `"2024-01-31T13:45:00"`, without one |
| `Date` | `"2024-01-31"` |
| `Time` | `"13:45:00"`, cut to the microsecond |
| `Json`, `JsonText` | A JSON document in quotes; a literal cannot hold `"`, so only numbers, words, arrays and `{}` |

A `Uuid` literal in a constraint is checked too, and written in the form SQLite stores a key in (upper case), which is what
a `Guid` parameter is bound as. A constraint that already had one is replaced by the next `migration create`. On SQLite, a key
that another tool stored in lower case is still another text.

`std::now()` is an instant: it goes into a `DateTime`, or into a `String` as the text each database writes it. On any other
member, `Date` and `Time` included, it is a build error (`ORM058`; `ORM049` for a `LocalDateTime`).

A reference takes the literals of the key it points to, and a custom scalar those of its base type. `Bool` has no literal,
and neither has a negative number other than a `Decimal`: pass a parameter.

A parameter has the type of the member. The one exception is a narrower number of the same family, which loses nothing:
`Byte`, `Short` and `Int` go into the larger integers, and `Float` into `Double`. Anything else is `ORM058`.

## Primary Keys And Concurrency

```dql
@primary id: Uuid;
@concurrency version: Int;
```

The primary member is the entity identity. A concurrency member participates in optimistic concurrency behavior for write paths.

## References

A single reference is written as the target entity type:

```dql
author: User;
```

Generated entities use explicit relationship load-state types, such as `Ref<T>`, so a relationship can be unloaded without pretending to be present.

### Foreign Keys

A single reference to an entity with a single-column key is a foreign key on both databases, named
`{table}_{column}_fkey`, such as `article_writer_id_fkey` (a name over 63 bytes, the limit of PostgreSQL, keeps its beginning
and ends in a hash). The column has the type of the key. So a write that refers to a row
that does not exist fails, and so does the delete of a row that is referred to (the default rule, `NO ACTION`). `on delete`
cannot be chosen.

A reference to an entity with a composite key, to one without a key, or to an abstract entity has no foreign key.

- **No index on PostgreSQL.** PostgreSQL does not index the referencing column by itself, and Goodb does not create the index.
  Without it, a filter by the reference, a collection read, and the delete of a referenced row scan the table. Create it
  yourself where that matters: `CREATE INDEX ON "app"."article" ("writer_id");`
- **References in both directions.** An entity may refer to itself, and two entities to each other. The constraints are checked
  by each statement, not at commit, so one of the two references has to be optional (`Team?`): insert that row first without
  it, then set it. Deleting them needs the same step the other way round. A row with a required reference to its own entity can
  only be inserted referring to itself or to a row that is already there.
- **SQLite.** The provider turns `foreign_keys` on for every connection it opens, and refuses a connection string with
  `Foreign Keys=False`. Other tools that write to the same file have to turn it on themselves.

#### Databases Created By Earlier Versions

`EnsureCreated` gives foreign keys to the tables it creates and leaves a table that exists as it is.

On **PostgreSQL**, `migration create` finds the foreign keys that the last migration does not have, even when the schema is
unchanged, and `migration apply` adds them. If a row refers to nothing, `apply` fails, names the table, the column and the
constraint, and changes nothing of that migration. The message has the query that lists those rows; here for `writer: Author` of entity `Article`
of module `app`:

```sql
SELECT child.*
FROM "app"."article" AS child
LEFT JOIN "app"."author" AS parent ON parent."id" = child."writer_id"
WHERE child."writer_id" IS NOT NULL AND parent."id" IS NULL;
```

Correct each row (point it to a row that exists, set it to `NULL` if the reference is optional, or delete it) and apply again.
The constraint is added while PostgreSQL holds a lock that stops writes to both tables until every row is checked.

A column whose type was not the type of the key it refers to (a reference to a key declared with `@primary(…)`
was typed `Uuid`) is reported by `migration create` as a change to make by hand. Change it before applying the migration.

**SQLite** cannot add a constraint to a table that exists, and `dry-run` reports it as unsupported. To get the foreign keys,
[rebuild the table](https://www.sqlite.org/lang_altertable.html#otheralter); the same query, with `"app.article"` and
`"app.author"`, finds the rows that would break them.

## Collections

Relationship collections use collection type expressions:

```dql
posts: Set<Post>;
```

The designed relationship collection families are:

- `Set<T>` for unordered unique relationships.
- `List<T>` for ordered relationships.
- `Bag<T>` for unordered relationships that may contain duplicates.
- `Map<K, V>` for keyed relationships.

Generated relationship members use corresponding `RefSet<T>`, `RefList<T>`, `RefBag<T>`, and `RefMap<TKey, TValue>` load-state types.

## Current Sample

```dql
module app;

entity User {
  @primary id: Uuid;
  email: String;
  created_at: DateTime;
  bio: String?;
  posts: Set<Post>;
  @concurrency version: Int;
}

entity Post {
  @primary id: Uuid;
  title: String;
  author: User;
}
```

These are the entities of `samples/Goodb.Sample.Quickstart/schema/app.goql`.
