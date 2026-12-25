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
- A file declares its module first (`ORM095`).
- A reference points to the entity of its own module. A reference reaches only entities declared in the same file (`ORM002`).
- A unit whose module has no entity of that name gets the entity of the one module that declares it. When several do, the build
  fails (`ORM043`) and names them: write the unit in the module whose entity it means.

## Entity

A module declares an entity once, over all its files (`ORM013`); an `abstract entity` is the exception, since every file
that extends it declares it. SQLite has no schemas, so there a table is named `{module}_{entity}`: two entities that come
to the same name, such as `C` of module `a_b` and `B_C` of module `a`, are `ORM013` too.

An `abstract entity` has no table, so no reference or collection targets one (`ORM096`).

```dql
entity User {
  id: uuid primary;
  email: str;
  created_at: datetime;
  bio: str?;
  posts: Set<Post>;
  version: int concurrency;
}
```

Entity names are PascalCase. Member names are snake_case in GoodbQL and become PascalCase members in generated C#.

## Member Syntax

Members use:

```dql
name: TypeExpr;
```

By default, value members are required. Add `?` to mark an optional value:

```dql
bio: str?;
```

The sample schema uses scalar types such as `uuid`, `str`, `datetime`, and `int`.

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

`constraint check (…)` takes the same [predicates](queries-and-mutations.md#predicates) as `where`, over the members of the entity,
with no parameters. Unlike `where`, it accepts a text literal for a date, time or UUID, which the database reads. A single `=` and
arithmetic are not accepted.

A literal compared with a `DateTime` or a `Decimal` follows the rules of those types, below.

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
  `Meeting` of module `calendar` is `calendar_meeting`):

```sql
UPDATE "calendar_meeting"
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
  id: Uuid { constraint primary; }
  starts: LocalDateTime { constraint min("2000-01-01T00:00:00"); }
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

A constraint takes the name given with `as`. Otherwise the generator names it `{table}_{column}_{kind}`. PostgreSQL keeps
63 bytes of a name, so a generated name that is longer keeps its beginning and its kind, with a hash of the whole name
between them. A name given with `as` is used as written.

A migration recorded before names were shortened holds the long name, and the database holds it cut. The next
`migration create` records a rename, so the constraint is not dropped and checked again. `EnsureCreated` leaves a table
that exists as it is, so a table it created earlier keeps the cut names until a migration renames them.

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
| `Json`, `JsonText` | A JSON document in quotes; a literal cannot hold `"`, so only numbers, words, arrays and `{}` |

A literal of a constraint has the type of its member too. A `Date` or a `Time` bound, in `min`, `max`, `range`, their
exclusive forms, `one_of` or `check`, is written in quotes and reaches the DDL as a date or a time. A bound of `min`,
`max`, `range` or their exclusive forms on a `Float` or a `Double` is a number within the range of the type.

A `Date` or `Time` literal in `one_of` or `check`, and a bound at the first or last value of a type, are now written
differently in the DDL, so the next `migration create` after an upgrade replaces such a constraint. The drop counts as
destructive: `migration apply` asks for `--allow-destructive`.

A `Uuid` literal in a constraint is checked too, and written in the form SQLite stores a key in (upper case), which is what
a `Guid` parameter is bound as. A constraint that already had one is replaced by the next `migration create`. On SQLite, a key
that another tool stored in lower case is still another text.

`std::now()` is an instant: it goes into a `DateTime`, or into a `String` as the text each database writes it. On any other
member, `Date` and `Time` included, it is a build error (`ORM058`; `ORM049` for a `LocalDateTime`).

A reference takes the literals of the key it points to, and a custom scalar those of its base type. `Bool` has no literal:
pass a parameter.

A parameter has the type of the member. The one exception is a narrower number of the same family, which loses nothing:
`Byte`, `Short` and `Int` go into the larger integers, and `Float` into `Double`. Anything else is `ORM058`.

## Primary Keys And Concurrency

```dql
id: uuid primary;
version: int concurrency;
```

The primary member is the entity identity. A concurrency member participates in optimistic concurrency behavior for write paths.

A unique constraint over several members is written on the entity. It may name a single reference, which stands for its foreign key:

```goodbql
entity Shelf {
  id: Int { constraint primary; }
  warehouse: Warehouse;
  code: String;
  constraint unique on (warehouse, code);
}
```

The primary key and each unique constraint are the keys an [upsert](queries-and-mutations.md#upsert) can conflict on.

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

A column whose type was not the type of the key it refers to (a reference to a key declared with `constraint primary on (…)`
was typed `Uuid`) is reported by `migration create` as a change to make by hand. Change it before applying the migration.

**SQLite** cannot add a constraint to a table that exists, and `dry-run` reports it as unsupported. To get the foreign keys,
[rebuild the table](https://www.sqlite.org/lang_altertable.html#otheralter); the same query, with `"app_article"` and
`"app_author"`, finds the rows that would break them.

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
  id: uuid primary;
  email: str;
  created_at: datetime;
  bio: str?;
  posts: Set<Post>;
  version: int concurrency;
}

entity Post {
  id: uuid primary;
  title: str;
  author: User;
}
```

This is copied from `samples/Goodb.Sample.Quickstart/schema/app.goql`.
