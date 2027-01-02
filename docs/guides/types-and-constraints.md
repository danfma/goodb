# Types, Constraints, And Indexes

Annotations, check constraints, indexes, date/time, decimal, JSON, and binary types, plus reusable `alias`, `scalar`, `trait`, and `abstract entity` declarations.

## Annotations

An annotation is `@name` or `@name(arguments)`. It has one place:

- What declares **one thing** takes its annotations **after** its type or name, and ends at the new line (or `;` before another item on the same line):
  `module sales @schema("vendas")`, `scalar Money extending Decimal @min(0)`, `name: String @max_length(120)`. Outside an entity, annotations of a single-line declaration stay on its line; `@` on the next line belongs to the declaration below.
- `@table(…)` stands **before** an `entity` or `external entity`; entity-level rules live in `rules { … }` at the end of the body.

A member with several may continue on the lines below, indented under it:

<!-- example:name customer -->
```goql
entity Customer {
  id: Long @primary
  code: String @unique
    @column("customer_code")
    @regex("^[A-Z]{3}[0-9]+$")
}
```

<!-- example:uses customer -->
```goql
scalar Money extending Decimal @min(0)

@table("tb_invoices")
entity Invoice {
  id: Long @primary
  number: Int
  issued_at: Date
  due_at: Date
  customer: Customer @column("customer_ref")
  total: Money

  rules {
    unique(customer, number)
    check(issued_at <= due_at, name: "invoice_dates")
  }
}

entity InvoiceLine { invoice: Invoice; position: Int; description: String; rules { primary(invoice, position) } }
```

| Annotation | On | Says |
| --- | --- | --- |
| `@primary`, `primary(…)` | a member or scalar; `rules`, with members | Primary key |
| `@concurrency` | a member or scalar | Optimistic concurrency token, counted by Goodb |
| `@generated` | a member | The database fills the key |
| `@default(value)` | a member | What an insert writes when the member is left out |
| `@unique`, `unique(…)` | a member or scalar; `rules`, with members | No two rows alike; with `where:`, a [partial unique index](#partial-unique-indexes) |
| `@index`, `index(…)` | a member; `rules`, with members | An [index](#indexes) |
| `@check(expression)`, `check(expression)` | a member or scalar; `rules` | A condition each row meets ([or SQL](#checks-written-in-sql)) |
| `@one_of(a, b, …)` | a member or scalar | One of these values |
| `@min(n)`, `@max(n)`, `@range(min, max)` | a member or scalar | Bounds, included; a `range` whose least is over its most is `ORM118` |
| `@min_exclusive(n)`, `@max_exclusive(n)` | a member or scalar | Bounds, left out |
| `@min_length(n)`, `@max_length(n)` | a member or scalar | Length: characters of a `String`, bytes of a `Bytes` |
| `@length(min, max)` | a member or scalar | Both bounds of the length, as one constraint; a least over the most is `ORM118`, and so is `@length(n)` |
| `@regex("…")` | a member or scalar | A pattern (PostgreSQL) |
| `@column("…")` | a member or a to-one reference | The name of its column |
| `@stored` | a member of an `extension` of a row | The table [keeps the computed member](#a-computed-member-that-the-table-keeps) in a column |
| `@foreign_key(name: "…")` | a to-one reference | The [name of its foreign key](references-and-collections.md#foreign-keys) |
| `@table("…")`, `@table("…", schema: "…")`, `@table(schema: "…")` | an entity | The name of its table and schema |
| `@schema("…")` | `module` | The database schema of its tables |

- On a member or a scalar, an annotation is about it and names no member. In the `rules` block of an entity, `primary`
  and `unique` say which members, and a `check` names them in its condition. Those names are identifiers, and each is
  checked (`ORM031`).
- `@length(1, 4096)` is one constraint, `CHECK (length(x) >= 1 AND length(x) <= 4096)`, with one name, as a table that
  exists often has it (`octet_length` for `Bytes`). `@min_length(1) @max_length(4096)` are two. The least length above the
  most is an error (`ORM118`).
- Every constraint takes `name: "…"`, the name of the constraint in the database. Named arguments come last.
- Constraints and `@column` of an abstract entity and of a trait are inherited, and so are the constraints of a custom
  scalar. `@table` is not: neither has a table.
- A composite primary key may name required references, along with other members. A reference to such an entity has
  [one column for each part](references-and-collections.md#references-to-a-composite-key). A key of one reference is not supported.
- Only `@check` and `@index` may be written twice on one declaration, and a `rules` block may have several `check`,
  `index`, `unique` and `policy` rules.
- A `query`, a `mutation` and a `group` have no annotation yet.

Errors: `ORM036` an annotation where it has no meaning (one after the name of an entity or a trait included), `ORM106` an unknown one, `ORM107` a repeated one, `ORM108` one
with nothing after it, `ORM109` wrong arguments.

### One Database Only

`database::thing` exists in that database only, and is written with `::`; the databases are `postgres` and
`sqlite`, and neither word is reserved. An annotation may be written `@postgres::name(…)` only when it changes the
database without changing the C# or the meaning of the model, so `@primary`, `@generated`, `@default`, `@concurrency`
and `@unique` never may. Four names take a database: [`@check`](#checks-written-in-sql), as `@postgres::check` or
`@sqlite::check`, [`@postgres::index`](#what-only-postgresql-has), which creates nothing on SQLite,
[`@postgres::column_type`](custom-types-and-database-features.md#column-types) and
[`postgres::policy`](multi-tenancy.md), which is only a rule of an entity; SQLite refuses the last two (`ORM391`,
`ORM358`). A prefix on any other is `ORM381`, an unknown database `ORM380`, and an unknown annotation behind a prefix
`ORM382`. In a migration, `postgres::sql { … }` and `sqlite::sql { … }` are SQL for one database
([migrations](migrations.md#sql-blocks)).

### Texts In An Annotation

A text in a schema goes to the database as it is written. The only escape is `\"`: a backslash followed by anything else
is a backslash and that character, so `@default("a\nb")` holds the four characters `a`, `\`, `n`, `b`. A unit is
different and reads `\"`, `\\`, `\n`, `\r` and `\t` ([queries and mutations](queries.md)).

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
| `@primary id: Uuid;` | `id: Uuid @primary` |
| `@max_length(3) scalar Code extending String;` | `scalar Code extending String @max_length(3)` |
| `@schema("public") module sales;` | `module sales @schema("public")` |
| `id: Uuid { constraint primary; }` | `id: Uuid @primary` |
| `name: String { constraint unique as user_name; }` | `name: String @unique(name: "user_name")` |
| `age: Int { constraint range(min = 0, max = 130); }` | `age: Int @range(0, 130)` |
| `email: String { annotation column("mail"); }` | `email: String @column("mail")` |
| `scalar Code extending String { constraint max_length(3); }` | `scalar Code extending String @max_length(3)` |
| `entity E { … constraint unique on (a, b); }` | `entity E { … rules { unique(a, b) } }` |
| `entity E { … constraint check (a < b) as ordered; }` | `entity E { … rules { check(a < b, name: "ordered") } }` |
| `entity E db("legacy", "tb_e") { … }` | `@table("tb_e", schema: "legacy") entity E { … }` |
| `@order_by(a, b desc) lines: List<Line>;` | `lines: List<Line>(order: [a, b desc])` |
| `@key(code) prices: Map<String, Price>;` | `prices: Map<String, Price>(key: code)` |
| `module sales db("public");` | `module sales @schema("public")` |
| `@unique(a, b) entity E { … }` | `entity E { … rules { unique(a, b) } }` |
| `@check(a < b, name: "ordered") entity E { … }` | `entity E { … rules { check(a < b, name: "ordered") } }` |
| `@postgres::policy(…) entity E { … }` | `entity E { … rules { postgres::policy(…) } }` |
| `select a { id, title }` | `select a { id; title }` (or separate lines) |
| `unique(a, b, nulls: same)` | `unique(a, b, distinct_nulls: false)` |

## Check Constraints

`@check(…)` takes the same [predicates](queries.md#predicates) as `where`, over the members of the entity,
with no parameters. Unlike `where`, it accepts a text literal for a date, time or UUID, which the database reads. A single `=` is not
accepted.

A `check` also computes: `+ - * / %` and `& | ~` over whole numbers, and `+ - * /` over `Double`, and
[the days of a `Date`](queries.md#days-of-a-date): `check(last_day - first_day >= 1)`. An instant takes
[a duration](queries.md#hours-minutes-and-seconds-of-an-instant): `check(until >= starts + minutes(5))`. `&` and `|` bind between
comparison and `+ -`, as both databases read them, so `n & 1 == 0` is `(n & 1) == 0`. What the two databases would compute
differently is refused (`ORM132`): arithmetic on a `Decimal` or a `Float` (SQLite computes both in another way), `%` of a
number with a fraction, `+` of two texts, a condition that is not one, and `like` and `? :`. Nor does a `check` read the parts of a date or
of a moment (`at.year`), or inside a `Json`: write those in [SQL](#checks-written-in-sql). A text that does
not parse is a syntax error (`ORM001`, `ORM020`). A
[schema that runs on PostgreSQL alone](custom-types-and-database-features.md#a-schema-that-runs-on-postgresql-alone) computes more.

A `check` calls `upper`, `lower`, `trim`, `length`, `contains`, `starts_with` and `ends_with`, with
[the meaning that they have in a query](queries.md#text):

```goql
entity Member {
  id: Uuid @primary
  name: String @check(name == trim(name) && length(name) > 0)
  email: String @check(contains(email, "@") && !ends_with(email, "@"))
  code: String @check(starts_with(code, "BR-"))
}
```

- **Beside these and the three durations, no function is called there** (`ORM374`), and `now()` is `ORM132`. Nor is one of your module: one that has a name of
  these, as `function lower(…)` or `function minutes(…)`, [comes first](queries.md#the-functions-of-the-language), so the build refuses `lower(email)` and
  asks for `std.lower(email)`.
- **`lower` and `upper` of SQLite change the ASCII letters only**, as in a query and in an index. `É` passes
  `@check(email == lower(email))` on SQLite, and PostgreSQL, which follows the collation of the database, refuses it. The build
  warns of it (`ORM066`), except where PostgreSQL alone holds the check.
- `%` and `_` in the searched text are themselves, and the case counts.

A check passes where its condition is unknown, which is what a missing value makes of a comparison: a row without a
`level` passes `@check(level <= 5)`. `??` says what a missing value counts as, with the rule of
[`??`](queries.md#choices): `@check((level ?? 0) <= 5)`. A `??` over a `Decimal` or a `Float` is `ORM132`,
as SQLite would compare it in another way than the column; a `postgres::policy` and a schema of PostgreSQL
alone take it.

A check computes in the types C# gives, so `b * b` over two `Byte` or `Short` columns is an `Int` and `n + 0.5` over a `Long`
is a `Double`. Where PostgreSQL would compute in a narrower type, or exactly, the definition states the type
(`CAST("b" AS integer) * "b"`), and only there. `EnsureCreated` and the migrations leave a constraint that exists as it is,
also when a later version of Goodb would write it in another way: replace it with a `sql` block. Whole numbers
written together stay whole, as in C#: `price >= 1 + 2` compares with 3, and `1 / 2` is 0. A computation of them that
[leaves its type](queries.md#computations-over-literals) is refused (`ORM132`).

A division by a column is not the same on the two databases. Where `d` is 0, `n / d > 0` or `n % d > 0` fails the statement on
PostgreSQL, while SQLite computes NULL, which a check accepts. Add `d != 0` to the condition to refuse the row: PostgreSQL may
still report the division first, so the error differs, but both refuse.

A literal compared with a `DateTime` or a `Decimal` follows the rules of those types, below.

### Checks Written In SQL

What GoodbQL cannot say is written in SQL, and says so with `language: "sql"`:

```goql
entity Invoice {
  id: Long @primary
  code: String
  amount: Int @postgres::check(amount > 0, name: "positive")
  issued_at: Date
  due_at: Date

  rules {
    check(issued_at <= due_at, name: "invoice_dates")
    check("replace(code, ' ', '') = code", language: "sql", name: "code_no_spaces")
    postgres::check("code ~ '^[0-9]+$'", language: "sql", name: "code_digits")
  }
}
```

- **Without `language:` the condition is GoodbQL**, which the build checks. Write it without quotes, as in the check
  `invoice_dates`; `@check("amount > 0")` means the same. `language:` takes `"goql"`, the default, and `"sql"` (`ORM500`).
- **SQL is a text** (`ORM501`) and has to have a `name:` (`ORM502`). The text is written into the definition as it is,
  with `\"` read as a quote, in parentheses. Goodb does not read it: it only refuses what would leave the parentheses, an
  unmatched parenthesis, a `;` or a comment outside quotes, or a quoted text that is not closed (`ORM503`). It names
  columns, not members.
- **An SQL that the database refuses is found when the migration runs**, or when `EnsureCreated` creates the table, not by
  the build. `@check` without a prefix gives the same text to both databases, so both have to understand it.
- **A prefix keeps a check to one database**, whatever its language: `@postgres::check`, `@sqlite::check`. A name may be
  written once for each database, for a rule that each spells its own way; otherwise a repeated name is `ORM032`.
- It stands in `rules` of an entity, an abstract entity or a trait, and on a member, where the SQL still has to name the column.
  It does not stand on a `scalar` (`ORM504`), whose members have columns of different names.
- A rename of a column leaves the SQL as it was written: see [migrations](migrations.md#checks-written-in-sql).

## Constraint Names

A constraint takes the name given with `name: "…"` in its annotation. Otherwise the generator names it `{table}_{column}_{kind}`. PostgreSQL keeps
63 bytes of a name, so a generated name that is longer keeps its beginning and its kind, with a hash of the whole name
between them. A name given with `name:` is used as written, so two that are the same in their first 63 bytes are one name
and a build error (`ORM032`). The same holds for two columns of an entity, the key of a reference (`owner_id`) among them,
and for two tables of a module (`ORM013`). A project of
[SQLite alone](custom-types-and-database-features.md#a-schema-that-runs-on-sqlite-alone) tells columns and tables apart
by the whole name.

Two constraints of a table can come to one generated name, as two `check`s declared on an entity do. One that repeats
another is left out. When they say different things it is a build error (`ORM032`), and one of them needs a `name:`.
The generator does not number them, because a number would change with the order of the declarations.

A `unique` over the columns of the key adds nothing, and PostgreSQL keeps one constraint for both, so it is left out. When
a member declares the key without a name and the `unique` has one, the key takes that name.

A table that was created before names were shortened holds the long name cut by PostgreSQL. A migration that renames or
removes such a constraint looks it up by that cut name. `EnsureCreated` adds no constraint to a table that exists.

## Indexes

```goql
entity User { id: Long @primary }

entity Ticket {
  id: Long @primary
  tenant_id: Long
  created_at: DateTime
  status: String
  venue: String
  name: String
  deleted_at: DateTime?
  email: String @index
  owner: User @index

  rules {
    index(tenant_id, created_at desc)
    index(status, where: status == "open", name: "ix_ticket_open")
    unique(venue, name, where: deleted_at is null)
  }
}
```

`@index` changes nothing in the C# or in what a query means. It is created on both databases, by `EnsureCreated` and by
[migrations](migrations.md#indexes).

- In the `rules` block of an entity, `index` names the members in the order of the index, each followed by `asc` or
  `desc` if wanted. After the type of a member, `@index` indexes that member alone and names none. An `abstract entity`
  and a `trait` give their indexes to who extends them, each over its own table.
- A reference stands for its columns. A collection of values is one column and may be a member; a collection of entities
  and a `JsonText`, which PostgreSQL does not order, may not (`ORM508`), and neither may a member named twice. A project of
  SQLite alone may index a `JsonText`.
- `reference.part` is the column that the reference holds for one part of its target and no other, as in
  [a key](references-and-collections.md#a-key-names-every-column-it-has): `index(room.id, day)`, and
  `unique(tenant_id, room.id, day, where: cancelled_at is null)`. `include:` takes whole members alone (`ORM510`).
- A column that several members bring, as [references that
  share](references-and-collections.md#references-that-share-members-of-the-owner) a tenant do, is in the index once, at
  its first place. A member that adds no column is refused (`ORM508`): write `index(tenant_id, child)`, not
  `index(child, tenant_id)`, and not `index(room, room.id)`.
- `where:` indexes only the rows that meet a condition, written as that of [`@check`](#check-constraints) without quotes.
  It reads the members of the entity, and a part of the key of a reference that the entity holds, as a
  [check](#check-constraints) does: `index(room.id, day, where: room.id is not null)`. Any other path through a reference, a
  subquery, a parameter, `now()` and `session.` are refused (`ORM509`), as the databases refuse them.
- What GoodbQL cannot say is written in SQL, as in a [check](#checks-written-in-sql): `index(at, where: "deleted_at IS
  NULL", language: "sql", name: "ix_live")` in `rules`, and the same on `unique(…, where:)`. It names columns, takes a
  `name:` (`ORM502`), and the database reads it, not the build. A renamed column leaves the text as it was: remove the
  index and add it with the new name in that migration, or SQLite refuses to build the table again. Such an index in a
  `trait` that two entities extend would have one name twice (`ORM032`).
- Members have no `nulls first` or `nulls last`: each database keeps its own place for NULL.
- A member may be [the call of a function](#an-index-over-a-function). There are no other expressions, no operator classes
  and no form for a collation: an index with one of those is made in `postgres::sql`.
- A name that is not given is `{table}_{columns}_idx`, with the name of a function before the columns that it reads, cut at 63 bytes with a hash where it does not fit. On SQLite,
  which has one set of names for the whole file, the derived name of an index of a table without `@table` starts with the
  module, as the table does. Two declarations that say the same are one index; two that say something else and would have
  one name are `ORM032`, and one of them needs `name:`.
- `EnsureCreated` creates, on a table that exists, the indexes that are missing by name, and leaves the others. It fails, and
  makes nothing, where such a table has no column for one or holds rows that a partial `unique` refuses. For each index
  that is missing, PostgreSQL asks for the owner of the table, and holds back writes to it until `EnsureCreated`
  ends: where that matters at the start of an application, use migrations.
- Goodb creates no index that the schema does not say, not even for a [foreign key](references-and-collections.md#foreign-keys).

### Partial Unique Indexes

`unique(…, where: …)` in `rules` says that no two rows that meet the condition are alike. It is an index and **not a
constraint**: no foreign key, `Map` key or `GetAsync` relies on it. It takes no `desc`, its derived name ends in `_key`,
and `primary` takes no `where:`.

An [upsert](mutations.md#upsert-matched-by--else) may name its members after `matched by`; the build writes the condition of
the index.

### An Index Over A Function

A member of `index(…)`, `postgres::index(…)` and `unique(…)` may be the call of
`upper`, `lower`, `trim` or `length`, which need no declaration, or of a
[function that the schema declares](custom-types-and-database-features.md#functions-of-the-database), so that the database finds
or refuses rows by its result:

```goql
entity Account {
  id: Long @primary
  email: String
  name: String
  opened_on: Date
  closed_at: DateTime?

  rules {
    unique(lower(email), where: closed_at is null)
    index(lower(name) desc, opened_on)
  }
}
```

It creates `CREATE UNIQUE INDEX … ON "account" (lower(email)) WHERE …`: `Ada@x.org` and `ada@x.org` are one address. A
query uses the index when it writes the same call, `where lower(a.email) == lower(email)`. Under a policy PostgreSQL does not: see
[an index over a call and a policy](multi-tenancy.md#an-index-over-a-call).

- The arguments are value members of the entity and literals. An operation, another call, a value of the session and a part
  of a reference are refused (`ORM692`): declare one function of the database that does it all. `sent_at ?? created_at` is
  one too: create a function that is `IMMUTABLE` and does it, and declare it as
  `function first_of(a: DateTime?, b: DateTime): DateTime = postgres::"public.first_of", sqlite::"coalesce"`. A reference, a collection of
  entities, a wrong type and a call that reads no member are `ORM508`.
- A member that can be null needs a parameter with `?` where the function is declared, as in
  `function initials_of(name: String?): String? = "initials"`. Those of the language take it as it is. Two nulls are two values, unless the index says [`distinct_nulls: false`](#nulls-that-are-the-same).
- A `unique` over a call is an index and **not a constraint**, as one with `where:`: no reference, `Map` key or `GetAsync`
  relies on it, and `matched by` does not name it. `else discard` alone meets it.
- **The function has to give the same for the same value**, and the build cannot know whether it does. PostgreSQL refuses,
  when the index is made, one that is not `IMMUTABLE`. On SQLite, one that your program registers has to be
  [registered as deterministic](custom-types-and-database-features.md#on-sqlite) (`isDeterministic: true`), on every
  connection that writes to the table. One that is not deterministic, or is not there, is refused when the index is made:
  give `EnsureCreatedAsync` a data source that registers it. `migration apply` has no function of your application, so
  there an index is over those that SQLite has.
- **`lower` of SQLite changes the ASCII letters only**: `É` and `é` stay two values there and are one on PostgreSQL,
  which follows the collation of the column. Register a function of yours, and
  declare it, where that matters.
- SQLite compares a `Decimal` that a function gives as text, so a `unique` over one is refused where the project has
  SQLite (`ORM508`).
- The function needs a name for each database that has the index: write `postgres::index(…)` for one that only PostgreSQL
  has.

### An Index Over A Computed Member

A member that an [`extension`](advanced-units.md#computed-members-of-a-type) computes of the row is named in `index(…)`,
`postgres::index(…)` and `unique(…)` as a stored one, alone or beside others:

```goql
entity Sale {
  id: Int @primary
  total: Decimal
  discount: Decimal?
  code: String

  rules {
    index(net desc, id)
    unique(short_code)
  }
}

extension Sale {
  net: Decimal { this.total - (this.discount ?? 0) }
  short_code { trim(this.code) }
}

query sales_above(least: Decimal) {
  from s in Sale
  where s.net > least
  select { s.id; s.net }
}
```

It creates `CREATE INDEX … ON "sale" (("total" - coalesce("discount", 0)) DESC, "id")`. The index and the query have one text,
with the literals of the body in it, so PostgreSQL searches the index under a generic plan too.

- **The body has to give the same for the same row.** One that reads `now()`, here or in what it calls, is refused (`ORM508`). One
  that calls a function of the database is held to what [an index over a function](#an-index-over-a-function) is: PostgreSQL refuses
  a function that is not `IMMUTABLE`, and SQLite one that is not deterministic, when the index is made. `@pure` promises no index, and lets a body read the call twice.
- A body that an index cannot hold is `ORM508`, which says what of it. On SQLite that is also a comparison of two `Decimal`, as
  `this.net > 50`, and `ends_with`, which SQLite computes in a query of its own: write `postgres::index(…)` where PostgreSQL alone needs it, or store the value in a member.
- A `unique` over one is an index and **not a constraint**, as one over a call: no reference, `Map` key or `GetAsync` relies on it, and
  `matched by` does not name it. `else discard` without `matched by` meets it.
- `primary`, `where:` and the `rules` of a materialized view name no computed member. `include:` takes one that the table
  [keeps](#a-computed-member-that-the-table-keeps).
- As with a call, PostgreSQL may not search it for a role that a policy holds: see
  [an index over a call and a policy](multi-tenancy.md#an-index-over-a-call). It does where the table keeps the member.
- **A change of the body needs a migration**, which makes the index again:
  [Indexes Over Computed Members](migrations.md#indexes-over-computed-members). Until it is applied the rows are right, and the index is
  not searched.

### A Computed Member That The Table Keeps

`@stored` after the name of a computed member, or after its type, makes it a column that the database computes when the row is
written:

```goql
entity Payment {
  id: Int @primary
  created_at: DateTime
  paid_at: DateTime?

  rules {
    index(moment desc, id)
  }
}

extension Payment {
  moment @stored { this.paid_at ?? this.created_at }
}

query payments_since(start: DateTime) {
  from p in Payment
  where p.moment >= start
  order by p.moment descending
  select p { id; moment }
}
```

```sql
"moment" timestamp with time zone GENERATED ALWAYS AS (COALESCE("paid_at", "created_at")) STORED NOT NULL
```

It is the same member. To put `@stored` on it or to take it away changes no unit and no result: what reads the member reads the
column. `select p` does not bring it, the C# type does not have it, and no statement writes it. What changes is where the work is done.
Without it each read computes the value; with it the table is larger, and a write computes it once. Use it where

- an index over the member has to serve a role that a [policy](multi-tenancy.md#an-index-over-a-call) holds;
- `postgres::index(…, include: moment)` is to give the value without reading the table;
- the member costs much to compute and is read often.

What it takes:

- **The extension is of an entity, an `abstract entity` or a `trait`**, and every table that gets the column is of the module that
  writes the extension. Over a `view`, a `record`, a value type or an external entity it is `ORM710`.
- **The body is one that [an index](#an-index-over-a-computed-member) takes**, by the same rules: no `now()`, no session value, no
  other row, no time zone. What one database of the project cannot keep is `ORM710`, which names the database. It may read another
  member that is kept.
- The column has the type of the member, and is `NOT NULL` where the member always has a value. `@column("…")` beside `@stored` gives
  it a name.
- On PostgreSQL the column takes what the body gives as it is. Over a `String` in a column of `citext` or `char(n)`, which compares
  otherwise, or a `Uuid` in a column of `text`, it is `ORM710`. One number type for another is taken.
- A `check`, a `policy`, a key, `matched by` and `returning` take no computed member, with `@stored` or without it.

Another body makes the column again, which writes the whole table: see
[Computed Members That The Table Keeps](migrations.md#computed-members-that-the-table-keeps). A computed column that is not kept
(`VIRTUAL`) cannot be said.

### Nulls That Are The Same

Two nulls are two values to a `unique`, so it takes any number of rows without the member. `distinct_nulls: false` makes them one:

```goql
entity Product {
  id: Long @primary
  shop: Int
  code: String?

  rules {
    unique(shop, code, distinct_nulls: false)
  }
}
```

A shop has one product without a code, and the second is refused. Null stays apart from every value, the empty text
included.

- PostgreSQL creates `CREATE UNIQUE INDEX … (shop, code) NULLS NOT DISTINCT`, which **needs PostgreSQL 15**. An older one
  answers with a syntax error at `NULLS`: `migration apply` and `EnsureCreatedAsync` fail there, and the migration leaves
  nothing behind. SQLite creates `… (shop, ifnull(code, ''), code IS NULL)`, on any version, and does not search by `code`
  with it. That expression compares text exactly, whatever collation a table that Goodb did not make gives the column.
- One member of the key at least has to be optional: over members that all have a value it changes nothing, and is an error
  (`ORM510`).
- It stands beside `where:`, `name:` and the call of a function, whose null is one value too. `index(…)` does not take it.
- `distinct_nulls: true` says what a `unique` is without it, and changes nothing. Also over one member alone it is written in
  `rules`, and not in the `@unique` of the member (`ORM624`).
- It is an index and **not a constraint** on both databases, as one with `where:`: no reference, `Map` key or `GetAsync`
  relies on it.
- An [upsert](mutations.md#upsert-matched-by--else) names one without the call of a function: `matched by p.shop, p.code` meets the row without a code when
  the code is missing. `==` in a `where` still finds no row with a missing value.
- It holds all that a `unique` without the argument holds over the same members, so one of the two is enough: both are a warning
  at the one without it (`ORM705`). Where SQLite has to search by the members, add an `index(…)`.

### What Only PostgreSQL Has

```goql
entity Event {
  id: Long @primary
  venue: String
  status: String
  name: String
  tags: List<String> @postgres::index(using: "gin")

  rules {
    postgres::index(venue, include: (status, name))
  }
}
```

`using:` is `"btree"`, `"hash"`, `"gin"`, `"gist"` or `"brin"`, and `include:` is a member, or members in parentheses,
that the index carries without ordering by them. SQLite creates nothing for a `postgres::index`. The build refuses
(`ORM510`) `desc` with a method other than `btree`, several members with `hash`, `include:` with a method other than
`btree` and `gist`, a member whose columns are all in the key of the index and is in `include:`, `using:` or `include:`
on an `index` or a `unique` without the `postgres::` prefix, and `sqlite::index`. Whether the method can index the type
of a column is left to PostgreSQL: `gin` over a `String`, say, needs an extension.

### Periods That Do Not Overlap

Two bookings of one room may not hold it at the same time. A `unique` refuses equal times only; `postgres::no_overlap`
refuses two periods that share a moment:

<!-- example:name booking -->
<!-- example:property GoodbDatabases=PostgreSql -->
```goql
postgres::extension btree_gist

entity Room { id: Uuid @primary; name: String }

entity Booking {
  id: Uuid @primary
  room: Room
  starts: DateTime
  ends: DateTime
  cancelled_at: DateTime?

  rules {
    check(starts < ends)
    postgres::no_overlap(starts, ends, per: room, where: cancelled_at is null)
  }
}
```

```sql
CONSTRAINT "booking_room_id_starts_ends_excl"
  EXCLUDE USING gist ("room_id" WITH =, tstzrange("starts", "ends") WITH &&) WHERE ("cancelled_at" IS NULL)
```

- **PostgreSQL alone.** SQLite cannot refuse periods that overlap, and a test there would pass with a room booked twice. So a
  project whose `GoodbDatabases` has `Sqlite`, alone or too, does not build with the rule (`ORM036`).
- The start and the end are two members of one type: `DateTime`, `LocalDateTime` or `Date`, or a `scalar` over it.
- **The end is exclusive**, for every type: a booking begins when the other ends. A `Date` is no exception: who leaves on the
  12th frees the 12th. Where the last day belongs to the period, as in a leave or a rental by day, write
  [`includes_end: true`](#a-period-that-has-its-last-day): without it, 10 to 12 and 12 to 14 would both be taken.
- **It needs `check(starts < ends)`** in the `rules` of the entity, or brought by a trait or an abstract entity (`ORM036`). A
  period of no length overlaps nothing, so two of them would both be taken. `check(ends > starts)` counts, and so does one
  side of `&&`; `<=` (without `includes_end: true`), a side of `||` and a check in SQL do not.
- **A missing end is no end**: the row holds from its start on. A missing start would hold since ever, so the start is
  required, unless the rule leaves those rows out: `where: starts is not null`.
- `per:` says what two periods have alike to be judged: a member, or several in parentheses, `per: (hall, seat)`. A reference
  stands for all its columns, and one part of it is not taken. A collection, a `Json` and a column of `citext` are refused
  (`ORM508`). A row without a value there overlaps with none. Without `per:`, no two periods of the table overlap.
- `per:` needs the extension [`btree_gist`](custom-types-and-database-features.md#extensions-of-postgresql), in any schema:
  `postgres::extension btree_gist`. Without `per:` none is needed.
- `where:` is that of an index, SQL included: `where: "…", language: "sql", name: "…"`. The check is about all the rows, a
  cancelled booking too.
- The name is `{table}_{per}_{start}_{end}_excl`, or that of `name:`.
- `EnsureCreatedAsync` makes the rule with the table, and adds it to no table that exists: a
  [migration](migrations.md#periods-that-do-not-overlap) does.

`UNIQUE (room_id, period WITHOUT OVERLAPS)` of PostgreSQL 18 is another thing: it is over one column of a range type.

**Writing.** A refused row is the exception of the driver, as for a `unique`: `PostgresException` with `SqlState` `23P01`
(`PostgresErrorCodes.ExclusionViolation`) and the name of the constraint. One that the check refuses is `23514`. The rule is no
key: `matched by` cannot name it, so `else keep` and `else update` do not answer for it, and an upsert by another key that
overlaps fails with `23P01`. `else discard` without `matched by` covers it, and is how one books a room if it is free:

<!-- example:uses booking -->
<!-- example:property GoodbDatabases=PostgreSql -->
```goql
# Null where the room is taken.
mutation book_if_free(id: Uuid, room: Uuid, starts: DateTime, ends: DateTime) {
  insert Booking b { b.id = id; b.room.id = room; b.starts = starts; b.ends = ends }
  else discard
  returning b
}
```

It does not say which rule met, and does not cover the check. Of a list, the first of two that overlap stays.

**Two plain inserts that race for one free period may end in a deadlock**: PostgreSQL answers one of them with `40P01` in
place of `23P01`, once it has waited for its `deadlock_timeout`. One row stays in every case. There are two ways to have none. One is `else discard`. The other
is to lock the row of the parent first, in the same transaction:

<!-- example:uses booking -->
<!-- example:property GoodbDatabases=PostgreSql -->
```goql
query lock_room(id: Uuid) {
  from r in Room
  where r.id == id
  lock r to delete
  select one r
}
```

Call `lock_room` and then the insert. Those who book one room wait for each other, and those of other rooms do not. The rule
stays needed: it holds where somebody forgets the lock.

**Moving.** Each row is checked as it is written, so two bookings do not change places in two updates, and one `update` that
moves two adjacent ones an hour later is refused. In one transaction, move the first to a time far away, then the second to
its place, then the first to where the second was. To move many, all go far away and come back.

**Reading.** `where b.room == room && b.starts < ends && b.ends > starts` finds what holds a room, and **does not use the period
in the index**: the index finds the room, and every booking of that room is read. That is little for the bookings of one room,
and the whole table where no room is given.

#### A Period That Has Its Last Day

A leave from the 10th to the 12th holds the 12th too. `includes_end: true` says so:

<!-- example:property GoodbDatabases=PostgreSql -->
```goql
postgres::extension btree_gist

entity Person { id: Uuid @primary; name: String }

entity Leave {
  id: Uuid @primary
  person: Person
  first_day: Date
  last_day: Date

  rules {
    check(first_day <= last_day)
    postgres::no_overlap(first_day, last_day, per: person, includes_end: true)
  }
}
```

```sql
CONSTRAINT "leave_person_id_first_day_last_day_excl"
  EXCLUDE USING gist ("person_id" WITH =, daterange("first_day", "last_day", '[]') WITH &&)
```

- 10 to 12 and 12 to 14 overlap, and 10 to 12 and 13 to 13 do not. A missing end is no end, as without it.
- It is for two members of `Date`, or of a `scalar` over it. With a `DateTime` or a `LocalDateTime` it is `ORM036`: two bookings
  where one ends when the other begins would collide.
- It needs `check(first_day <= last_day)`, and `<` counts too. A period of one day has the same day twice.
- `includes_end: false` means what its absence means.
- The derived name is the same with and without it, so two rules over the same members need a `name:` (`ORM032`).

## DateTime

A `DateTime` is an **instant, in UTC**, on both databases and on every path: parameters, literals, `now()`, entities,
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
  offset), so that the order of the texts is the order of the instants. `now()` produces the same format, to the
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
  id: Uuid @primary
  starts: LocalDateTime @min("2000-01-01T00:00:00")
  cancelled: LocalDateTime?
}
```

| | `DateTime` | `LocalDateTime` |
| --- | --- | --- |
| Means | An instant | A date and time without a zone |
| PostgreSQL column | `timestamptz` | `timestamp without time zone` |
| SQLite column | `TEXT`, in UTC | `TEXT`, as written |
| `Kind` to write | `Utc` or `Local` | `Unspecified` |
| `Kind` read back | `Utc` | `Unspecified` |
| `now()` | Yes | No (`ORM049` assigned, `ORM048` compared) |
| Literal | `"2024-01-31T13:45:00Z"` (`ORM046`) | `"2024-01-31T13:45:00"` (`ORM050`) |

- **Writing.** A `Utc` or `Local` value throws `ArgumentException` before anything is sent, since storing it would drop its zone.
  Convert it to the zone you mean, then use `DateTime.SpecifyKind(value, DateTimeKind.Unspecified)`. `new DateTime(2024, 1, 31, 9, 0, 0)`
  is already `Unspecified`.
- **Mixing** the two types in a filter, an assignment or a `check` is a build error (`ORM048`; `ORM044` through a `with` binding).
- **Converting.** `s.sold_at in zone "America/Sao_Paulo"` reads a `DateTime` as the `LocalDateTime` of a place, and
  [its members](queries.md#the-day-of-an-instant) are `date`, `time`, `year`, `month`, `day` and `hour`. The zone is a
  name of IANA: an offset or an abbreviation is refused. The way back is
  [`datetime(v.at.date, v.at.time, tz)`](queries.md#the-instant-of-a-date-and-a-time).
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

### Reading Values Inside A `Json`

A `query` or `mutation` reads a field inside a `Json` document by naming its object keys in brackets and declaring its expected type with `as`:

```goql
entity Event {
  id: Uuid @primary
  payload: Json
}

query high_value_events(city: String, minimum: Decimal) {
  from e in Event
  let total = e.payload["totals"]["gross"] as Decimal
  where e.payload["customer"]["city"] as String == city && total >= minimum
  order by total descending
  select {
    id = e.id
    city = e.payload["customer"]["city"] as String
    total = total
    label = e.payload["label"] as String ?? "unlabeled"
  }
}
```

- **Supported types:** `String`, `Bool`, `Byte`, `Short`, `Int`, `Long`, `Float`, `Double`, and `Decimal`. Any other type is a build error (`ORM671`), and leaving out `as Type` is `ORM670`.
- **Always optional:** the result is `Type?`, so it works in comparisons, joins, `let`, `??`, `is null` / `is not null`, `order by`, `distinct`, `into` records with an optional member, and `where` or assigned values of mutations. It also works through a reference (`o.event.payload["city"] as String`) and on a `let` holding a `Json`.
- **No failures and no coercion:** the database never throws because of what a document holds. It returns `null` when the column is SQL `NULL`, a key is missing, any step on the path is not a JSON object (including arrays: `["0"]` reads the object key `"0"`, never an array position), the value is JSON `null`, the value has another JSON type (`"12"` as `Int`, `12` as `String`, or `true` as a number are all `null`), or a number cannot be held by the target type (such as `1.5` as `Int`, overflow, underflow, or a number whose precision or scale exceeds `Decimal`).
- **PostgreSQL and SQLite match:** both databases return the same answer for object keys with quotes, dots, `$`, brackets, spaces, non-ASCII characters, empty keys (`[""]`), numeric-looking keys (`["0"]`), duplicate keys (the last one wins), scientific notation (`1e2` as `Int` is `100`), and exact `Decimal` digits.
- **Where it is refused:**
  - `JsonText` cannot be read by key (`ORM673`); declare the member as `Json`.
  - Schema rules and migrations — `check`, `postgres::policy`, `index`, `unique`, `@default`, and `.goml` migrations — do not allow reading inside a `Json` (`ORM674`).
  - A whole `Json` is not read as another type: `as Type` follows a key (`ORM675`). Outside of a `Json`, `as` is a [cast](queries.md#casts).
- **Not in this version:**
  - Array positions (`[0]`) and dynamic keys from parameters (`[key]`) (`ORM672`).
  - `Uuid`, `DateTime`, `LocalDateTime`, `Date`, `Time`, `Char`, `Bytes`, or custom scalars as the target of `as` (`ORM671`).
  - Extracting a nested object or array as `as Json` (`ORM671`).
  - Writing a key inside a `Json` document (`e.payload["city"] = city`, `ORM676`); assign the whole `Json` member instead.
  - Expression indexes over a JSON key.

## Bytes

`Bytes` is binary content, such as a file, a digest or a key of a cipher: `bytea` on PostgreSQL and `BLOB` on SQLite.

```goql
entity Attachment {
  id: Uuid @primary
  content: Bytes @max_length(1048576)
  digest: Bytes @unique
  preview: Bytes?
}
```

- `==` and `!=` compare the content in the database, and `x in list` takes a `List<Bytes>` parameter. `length(a.content)` counts
  bytes, in a `@check` too; `@max_length`, `@min_length` and `@length` bound them.
- An empty value is not a missing one.
- There is no literal, so no `@default`: pass a parameter. For a required `Bytes` column, `migration create` writes three
  steps: the column as optional, a `todo` to replace by the SQL that fills it, and the column as required.
- Nothing orders it (`order by`, `<`, `min`, `max`), and it is no `@primary` or `@concurrency`, no `key:` of a collection and
  no element of a [collection of values](references-and-collections.md#collections-of-values). C# compares a `byte[]` by reference, so a lookup by it in
  memory would miss. `@unique` works.
- **The generated records compare references.** Two results with the same bytes are not `Equals`; compare them with
  `SequenceEqual`, or give a `scalar` over `Bytes` a [type of your own](custom-types-and-database-features.md#types-of-your-own-in-c) that compares by content.
- In a collection of a shape, SQLite sends the rows as JSON, which holds no bytes: each value travels as twice its size in
  hexadecimal text and is decoded as it is read. PostgreSQL sends an array of `bytea`.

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
mutation takes. A numeric member takes unquoted numbers, a `String` or a `Char` quoted text, a `Bool` `true` or `false`,
and anything else is `ORM058`. A constraint with more or fewer arguments than it takes, or with a length that is not a
whole number, is `ORM118`. A value of `one_of` is one that the member can hold, so a fraction, an exponent or a number
out of range on an integer member, and a text of more than one character on a `Char`, is `ORM058`, as in a `check` with
`in`; a bound is only compared with, and `@max(2.5)` on an `Int` is taken. In the `rules` block of an entity the
constraints are `check`, and `unique` and `primary` with the names of members; any other constraint there is `ORM036`. A
constraint of a member is about that member alone, so a `@unique` or a `@primary` that names members there is `ORM036`
too.

A unit that writes a value that `one_of` does not list, or compares a member with one by `==`, `!=` or `in`, is a build
error (`ORM425`): the value is never stored, so it is never found. This looks at values written in the unit, not at
parameters, and not at a column of another [type](custom-types-and-database-features.md#column-types), which may compare otherwise. `<` and `>` take any value
of the type, and so does what a comparison falls back to by `??` or `? :`, as in `u.role == (role ?? "")`, which may be
meant to match no row. What an assignment falls back to is written, so it has to be listed. A member of an
`external entity` is left out, as its table is not asked for its constraints, and so is one of a trait that such an
entity extends. In a database that was taken over without the constraint, rows may
hold another value: pass it as a parameter to find them.

A comparison in a `check` follows the same rule: a member is compared with a literal of its type (`n > "5"` over an `Int` is
`ORM058`), and with a member whose type compares on both databases, which is its own type, another number for a number (but not a `Decimal` with a `Float` or a `Double`), and
`String` with `Char`. A `Bool` is written as `@check(done)` or `@check(!done)`. A `check` nests and chains only as far as
any [expression](queries.md#predicates) does.

## Names For Types And Shared Members

| | What it is | Has rules | |
| --- | --- | --- | --- |
| `alias` | another name for a type, a collection included | no | `alias Titles = Map<String, Title>` |
| `scalar` | a value with constraints | yes | `scalar Locale extending String @max_length(5)` |
| `trait` | members that entities reuse | those of the members | `trait Audited { created_at: DateTime }` |
| `abstract entity` | an entity that others inherit from, a table for each concrete entity | those of the members | `abstract entity Party { … }` |

An **alias** is gone after the build reads it: the C#, the SQL and the migrations are those of the type that it names. It
may name a value type, a `scalar`, an entity, a collection with its type arguments or another alias, may be declared after
its use and in any file of its module, and serves members, collections, the base of a scalar, `extending`, parameters and
the entity of a unit. It takes no annotation (a type with rules is a `scalar`) and no `?`, which stands where a member is
declared. An alias of nothing is `ORM320`, one of itself `ORM321`, an optional one `ORM322`, and a name that something
else has `ORM323`.

```goql
alias Money = Decimal

entity Invoice {
  id: Uuid @primary
  total: Money
  discount: Money?
}
```

A **scalar** is a type of its own name with rules that every member of it gets:

```goql
scalar Locale extending String @max_length(5)

entity Title {
  id: Uuid @primary
  locale: Locale
}
```

A unit declares a parameter with the name of a scalar too (`locale: Locale`, `locale: Locale? = null`,
`locales: List<Locale>`), of the C# type of its base, or of [a type of yours](custom-types-and-database-features.md#types-of-your-own-in-c). A parameter checks
no constraint of the scalar: the database checks what is written, and a value that no row can hold matches none. Every file
of a module that declares a scalar gives it the same base; two bases are `ORM660`, at each declaration (`ORM397` where one has `@csharp`). A `Set`, `Bag` or `Map`
parameter takes the value types only, not a scalar. A scalar has no name of a type of the language or of an entity of its
module (`ORM323`), and neither has an entity or a trait a value type's (`ORM413` for a `record`).

A **trait** is members that entities, abstract entities and other traits take with `extending`, as many as they like. It
has no table and no C# type or interface, is not queried and is no type of a member (`ORM324`). It takes what an
`abstract entity` takes, a `rules` block included, and is declared before what extends it, in
the same file. A trait reached by two ways counts once; two members of one name from two places are `ORM034`; a trait
extends traits alone.

```goql
trait Audited {
  created_at: DateTime
  updated_at: DateTime?
}

abstract entity Party {
  id: Uuid @primary
  name: String
}

entity Person extending Party, Audited {
  birth: Date
}
```

An **abstract entity** says that each entity that extends it *is* one of it, with a table of its own for each:

```goql
abstract entity Party {
  id: Uuid @primary
  name: String
}

entity Company extending Party {
  tax_number: String
}
```

## Tables The Build Refuses

| Code | Case |
| --- | --- |
| `ORM030` | A concurrency token that is not a number |
| `ORM155` | `@generated` on anything but a `Short`, `Int` or `Long` member that alone is the primary key |
| `ORM156` | `@default` on a `@generated` or `@concurrency` member, on a key (but that of a session value on a key of several members), or `now()` on a member that is no `DateTime`. A value that the member cannot hold is `ORM058` |
| `ORM157` | `@concurrency` on an optional member or a member of the key |
| `ORM032` | Two tables, constraints or indexes that would have one name in the database, in one file or in two. Every constraint counts in the names of its table; tables, `unique` and `primary` also in those of the schema. Names are compared as PostgreSQL cuts them (63 bytes) and without regard to case, and schemas exactly, which are those that `@schema("…")` and `@table("…", schema: "…")` give. SQLite has no schemas, so the name of an index has to be the only one among the tables and indexes of all modules, also in a project of PostgreSQL alone; it names no constraint in a schema, and asks for nothing more of one. Two references whose keys are over the same columns and refer to other things derive one foreign key name, which PostgreSQL refuses and SQLite takes: it is reported unless `GoodbDatabases` is `Sqlite` alone. The same holds for two references that are one foreign key twice, with the same target, key of it and columns: remove one, or give each its own columns |
| `ORM036` | More than one primary key (several members are one key with `primary(a, b)` in `rules`), an optional member in a key, a reference that is the only member of a key (the message says which members to declare and share with it), a member named twice, a line break in a database name, or a [`postgres::no_overlap`](#periods-that-do-not-overlap) that has no `check(starts < ends)`, no `btree_gist`, `includes_end: true` over members that are no `Date`, or a project of SQLite |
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

`now()` is an instant: it goes into a `DateTime`, or, assigned alone, into a `String` as the text each database writes
it. Units also [compare and compute with it](queries.md#now). On any other
member, `Date` and `Time` included, it is a build error (`ORM058`; `ORM049` for a `LocalDateTime`).

A reference takes the literals of the key it points to, and a custom scalar those of its base type.

A parameter has the type of the member. The one exception is a narrower number of the same family, which loses nothing:
`Byte`, `Short` and `Int` go into the larger integers, and `Float` into `Double`. Anything else is `ORM058`.
