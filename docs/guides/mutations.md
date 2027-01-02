# Mutations

Writing data with `mutation`: `insert`, `update`, `delete`, missing values, schema-filled members, `returning`, upserts (`matched by … else`), record parameters, bulk list inserts, `atomic` blocks, and `with` bindings.

## Mutation

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String;
  created_at: DateTime;
}
-->

<!-- example:define post goql
entity Post {
  id: Uuid @primary;
  title: String;
  status: String;
  author: User;
}
-->

<!-- example:uses user -->
```goql
mutation create_user(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
}
```

Mutations support `insert`, `update`, and `delete`. Assignment uses a single `=` inside insert and set bodies.

The right side may be computed. In `set`, it may read members of the row being changed (not through a reference), and `+=` and `-=` add to
and subtract from the stored value:

<!-- example:goql
entity Product {
  id: Uuid @primary;
  stock: Int;
  sold: Int;
}
-->
```goql
mutation take_stock(id: Uuid, n: Int) {
  update Product p
  where p.id == id && p.stock >= n
  set {
    p.stock -= n
    p.sold = p.sold + n
  }
}
```

The computation happens in the database, so no read comes first and concurrent commands do not lose each other's changes. A computed value
must convert implicitly to the member, as in C#, and must not be able to be missing when the member is required. `+=` also appends text. A
missing stored value stays missing. An `insert` has no stored row, so it takes computations over parameters and literals only.

The `where` of an `update` or `delete` takes the same predicates as a query, including references:

<!-- example:uses user, post -->
```goql
mutation archive_posts_of(email: String) {
  update Post p
  where p.author.email == email && p.status != "archived"
  set { p.status = "archived" }
}
```

### Rows With Others, And Without

The `where` of an `update` and of a `delete` takes `any` and `all` over a query, with the meaning that they have in a query:

<!-- example:goql
entity Batch {
  id: Uuid @primary;
  owner_id: Uuid;
  status: String;
  digest: Digest?;
}
entity BatchItem {
  id: Uuid @primary;
  batch: Batch;
}
entity Digest {
  id: Uuid @primary;
  status: String;
}
-->
```goql
mutation cancel_empty(owner_id: Uuid) {
  update Batch b
  where b.owner_id == owner_id
    && !any(from item in BatchItem where item.batch.id == b.id)
  set { b.status = "Cancelled" }
}

mutation delete_unsent(owner_id: Uuid) {
  delete Batch b
  where b.owner_id == owner_id
    && (b.digest is null || any(from g in Digest where g.id == b.digest.id && g.status == "Open"))
}
```

It is one statement, with an `EXISTS` for each query, and gives the number of rows that it wrote. `all` of no rows is true, so
`all(from item in BatchItem where item.batch.id == b.id select …)` also takes the batches without items.

- **What the query sees.** The policies and the session values of the tables that it reads hold in it, as in any query. It may read
  the table that is written, under another name, and on both databases it sees the rows as they were before the statement: a
  `delete` of the rows that have an equal one deletes both.
- **No `when` inside it** (`ORM612`), and so no `or where`: write `||`. A filter that is left out would write more rows.
- Only `any(from …)` and `all(from …)`. A collection by its name (`any(b.items)`), `count` and the other aggregates there, and any of
  them in an `insert` or in an `if`, are `ORM612`. The `set` of an `update` [takes each of them](#a-value-from-other-rows). Inside
  the query, everything that a query in parentheses takes is taken, but for `when`.
- With `order by` and `take` of an `update`, the rows are chosen among those that pass the whole `where`.

**Another transaction may add an item meanwhile.** On PostgreSQL, one that commits between what `any` reads and the end of your
transaction is not seen, and a batch with an item is cancelled. Where that matters, do one of these:

- Lock the parent first. In a transaction, read the batches with `lock b to delete`, and then run the mutation. An insert of an
  item that refers to a locked batch waits for the end of your transaction. The lock has to be `to delete`: the weaker ones
  let that insert pass.
- Let a constraint decide. For a `delete`, the foreign key of the item refuses to leave it without its batch, unless it has
  `@when_deleted(delete)`, which deletes the new item too.

SQLite has one writer at a time, so nothing is written between the two.

### A Value From Other Rows

The `set` of an `update` takes an aggregate over a query: `count`, `any`, `all`, `sum`, `average`, `min` or `max`, alone or in a larger
value. It gives one value for each row that is updated, and may read the members of that row:

<!-- example:goql
entity Case {
  id: Uuid @primary;
  owner_id: Uuid;
  entries: Int;
  closed_at: DateTime?;
}
entity Entry {
  id: Uuid @primary;
  case: Case;
  recorded_at: DateTime;
}
-->
```goql
mutation close_case(id: Uuid) {
  update Case c
  where c.id == id
  set { c.closed_at = max(from e in Entry where e.case.id == c.id select e.recorded_at) }
}

mutation count_entries(owner_id: Uuid) {
  update Case c
  where c.owner_id == owner_id
  set { c.entries = count(from e in Entry where e.case.id == c.id) }
}
```

- **What may be missing.** `min`, `max` and `average` of no rows are null, so a required member refuses them: give a value with `??`, as
  `max(from … select e.recorded_at) ?? now()`. `count` and `sum` of no rows are 0.
- **What the query sees** is what one in the `where` [sees](#rows-with-others-and-without): the policies hold, and the rows are those from
  before the statement, on both databases, also where it reads the table that is written.
- **Another transaction may change an entry meanwhile**, and the value that is written does not count it. In a transaction, read the case
  with `lock c to delete` first, which holds back new entries that refer to it. Where entries also change, or are deleted, read them with
  `lock e to update` too. No foreign key helps here. SQLite has one writer at a time.
- `+=`, `-=` and `??=` take one too, and so does an `update` with `order by` and `take`, for the rows that it chose.
- **Only in `set`, and only over a query.** `update … matched by`, `else update` and `insert` take none, nor is there a
  collection by its name (`count(c.entries)`; write `count(from e in c.entries)`) or a `when` inside the query: all are `ORM612`.
- An item of a `Set`, `List`, `Bag` or `Map` is a parameter, a literal or a `with` binding, so it takes none (`ORM065`). The
  query does not start from a collection behind a reference (`from e in c.owner.entries`): write the entity, with a `where`.

No parameter of a mutation has a default (`ORM062`): an argument that is forgotten would widen the rows it changes, or write
a value that nobody said.

A write that a database would refuse is a build error: an empty `insert` or `set` block (`ORM059`), a member assigned
twice (`ORM028`), a function of the standard library other than `now()` (`ORM065`, wherever it is written), and an `insert` that leaves out a required member or
reference (`ORM026`). Required means not marked `?` and not filled by the schema. The build knows only what the schema
declares, so write there what an existing database fills: `@generated` for a key, `@default` for a value.

## Assigning Only What Is Missing

`??=` writes a value where none is stored, and leaves the one that is:

<!-- example:goql
entity Lease {
  id: Uuid @primary;
  touched_at: DateTime?;
  note: String?;
}
-->
```goql
mutation touch_lease(id: Uuid, note: String?) {
  update Lease l where l.id == id
  set { l.touched_at ??= now(); l.note ??= note ?? "none" }
}
```

`a.x ??= b` is `a.x = a.x ?? b`, with the same rules, types and SQL; `b` is all that follows, a `? :` included. It goes
in `set`, in `else update` (and `update … matched by`) and in the data statements of migrations, and not in an `insert` or an
`overwrite`. The member on the left may be missing, or is a `String`. A reference, an item of a `Map` and a collection
take none, and `??= null` is refused.

- The row counts as updated, and its `@concurrency` member counts, even where each value was already there.
- In an upsert the left side is the stored row, not the one that the `insert` proposes.
- It is one statement, so two that run at the same time do not overwrite one another.

## Writing A Missing Value

A parameter written `name: Type?` may have no value, and `null` is that value where one is assigned:

<!-- example:goql
entity Membership {
  id: Uuid @primary;
  valid_to: Date?;
}
-->
```goql
mutation end_membership(id: Uuid, last_day: Date?) {
  update Membership m where m.id == id
  set { m.valid_to = last_day }
}

mutation reopen(id: Uuid) {
  update Membership m where m.id == id
  set { m.valid_to = null }
}
```

The C# parameter is `DateOnly?`, `string?` and so on, with no default: the caller always says it. It takes a value type or the
key of an entity (`seat: Seat?` is a `SeatKey?`), and no `List`, `Set`, `Bag` or `Map` (`ORM333`). A default,
as in `last_day: Date? = null`, is only for a query (`ORM062`).

`null` is also a branch of a `? :`, in the value assigned as [wherever a value is computed](queries.md#choices), nested ones
included. Its type is that of the member and of the other branch:

<!-- example:goql
entity Account {
  id: Uuid @primary;
  locked_until: DateTime?;
}
-->
```goql
mutation lock(id: Uuid, keep: Bool, until: DateTime) {
  update Account a where a.id == id
  set { a.locked_until = keep ? until : null }
}
```

Both branches `null` is refused, and a required member refuses such a value as it refuses `null` (`ORM065`). Alone in a condition,
a comparison or a selection, or beside another operator (`??`, `+`), `null` is `ORM001`. A reference to a composite key takes a
whole key, which a `? :` is not.

`null` is written in `insert`, `set`, `overwrite`, `else update` and a data statement of a migration. It goes,
as a `Type?` parameter does, to an optional member or an optional reference, all columns of its own for a composite one; a
member that a reference shares is not written. Assigning either to a required member is a build error (`ORM065`); a collection
of values is always required, and holds nothing as an empty collection. A `@default` member is written as missing, not as the
default: only leaving it out gives the default.

A `Type?` parameter is used as an optional member is: on the left of `??`, in arithmetic and text, in a selected value, as an
argument of a [function](advanced-units.md#functions-of-the-database) that takes a missing value, and in `is null` and `is not null`. While it
may be missing it is not compared or searched for (`==`, `<`, `in`, `like`, `contains`, the key of `map[key]`), it is no condition of its own, and
`skip` and `take` do not take it (`ORM065`). It is read as there
[where a condition asks first](queries.md#where-a-condition-asks-first), as in `owner is not null && r.owner == owner`. A filter of a query is left out without a value with
[`when`](queries.md#optional-filters).

### What The `where` Of An `update` Has Shown

A row that is written has passed the `where`. So what that shows with `is not null`, alone or joined by `&&`, is there in the `set` and
in the `returning`, and goes to a required member without a `??`:

<!-- example:goql
entity Order {
  id: Int @primary;
  total: Decimal;
  label: String;
  nick: String?;
}
-->
```goql
mutation lower_total(id: Int, by: Decimal?) {
  update Order o where o.id <= id && by is not null && o.total < by
  set { o.total = by }
  returning o.id
}

mutation take_nick() {
  update Order o where o.nick is not null
  set { o.label = o.nick; o.nick = null }
  returning { o.id; o.nick }
}
```

- A **parameter** is there in both. `where o.id == id && by is not null` is taken where the `set` alone reads `by`; `where by is not null` alone,
  which chooses no row, is still `ORM071`.
- A **member** of the row, or a reference, is there in the values of the `set`, which read the row as it was. In the `returning` it is there
  only if the `set` does not write it, nor a column that it shares: `o.nick` above is `string?`, and would be `string` without `o.nick = null`.
- Nothing under `||` or `!` counts, nor another comparison, as `o.nick != ""`.
- It is so of an `update … take` and of one that a `with` holds, and not of a `delete`, of `update … matched by`, or of an item that is added to or
  taken from a collection. `returning o` gives the entity, whose members keep their types.
- A trigger of yours that takes the value away again is not seen, and the read then fails. Return the member from a query there.

## Values The Schema Fills

<!-- example:name order_entity -->
```goql
entity Order {
  id: Long @primary @generated
  created_at: DateTime @default(now())
  status: String @default("open")
  version: Int @concurrency
  total: Decimal
}
```

| Member | Who writes it | May a command assign it? |
| --- | --- | --- |
| `@generated` | The database, at the insert | Only with `overwrite`, in an `insert` |
| `@default(value)` | Goodb, in the SQL of an `insert` that leaves it out | Yes, with a plain assignment |
| `@concurrency` | Goodb: 0 at the insert, `+ 1` in every `update` | Only with `overwrite`, in an `insert`; it is read and compared anywhere |
| [the `index` of a `List`](references-and-collections.md#list-with-an-index) | The statement of an `insert` that leaves it out: the next position of the owner | Yes, with a plain assignment |

A `@default(session.name)` is such a default, also on a member of a
[key of several members](multi-tenancy.md#the-tenant-in-the-key): the `insert` still returns the whole key.

<!-- example:uses order_entity -->
```goql
mutation place_order(total: Decimal) {
  insert Order o { o.total = total }
  returning o
}
```

`returning`, and a `with` binding, give what was filled. The XML documentation of the generated method names what the
command did not write: "Filled by the database: `id`. Filled by the schema: `created_at` = now, `status` = "open",
`version` = 0."

- An `insert` assigns at least one member, also when the schema could fill all of them (`ORM059`).
- A default stands for a member that is **left out**. An optional member that is assigned a
  [missing value](#writing-a-missing-value), `null` or a `Type?` parameter without a value, is stored as missing.
- Every [`now()`](queries.md#now) of one statement is the same instant.
- A plain assignment to a `@generated` or `@concurrency` member is `ORM158`.

### Writing Over A Filled Value

An import carries the keys and versions that the rows already have:

<!-- example:uses order_entity -->
```goql
mutation import_order(id: Long, total: Decimal, version: Int) {
  insert Order o {
    overwrite o.id = id
    overwrite o.version = version
    o.total = total
  }
}
```

`overwrite` stands in an `insert`, over a `@generated` or `@concurrency` member, and nowhere else (`ORM159`).

On PostgreSQL, a key that was written does **not** move the sequence of the column, so a later insert can draw the same key
and fail with a unique violation (`23505`). After an import, move the sequence once:

```sql
SELECT setval(pg_get_serial_sequence('"app"."order"', 'id'), (SELECT max("id") FROM "app"."order"));
```

SQLite goes on from the greatest key it has seen, and needs nothing.

## Returning

Without `returning`, every write command — plain `insert`, `update`, `delete`, list `insert`, `else discard`, `else update`, and `else update … if` — returns `ValueTask<int>`, the number of rows written (`1` for a plain `insert`, `1` or `0` when a conflict discards or a condition refuses). Its SQL has no `RETURNING`, so PostgreSQL asks a plain `insert` (without `else`) for no `SELECT` privilege and applies no `SELECT` policy to the new row.

To read back a `@generated` key or any columns, write `returning`:

<!-- example:uses user -->
```goql
mutation create_user_id(id: Uuid, email: String, created_at: DateTime) {
  insert User u {
    u.id = id
    u.email = email
    u.created_at = created_at
  }
  returning u.id
}
```

- `returning u` returns the entity.
- `returning u.id` returns a scalar.
- `returning { u.id; u.email }` returns a projection (at least one member; an empty `returning { }` is `ORM001`).
- It takes members of the row as they are. A computed or renamed value, as `returning u.visits + 1`, `returning lower(u.email)` or
  `returning { u.id; n = u.visits - 1 }`, is `ORM001`:
  compute it in C#, or in a query that reads the row.
- Of a reference it takes what the row holds, as a `select` does without a join:
  - **`p.author`** is the key of the reference, as `UserKey`, or `UserKey?` of an optional one. A reference `by (code)` gives the type
    of that key.
  - **`p.author.id`** is one member of the key, also one of several or one that is `shared`. Of an optional reference it is nullable.
  - **`p.author.email`** is not in the row: it is `ORM065`. Read it in a query.
  - A part has the name that it has in the other entity, so `{ p.id; p.author.id }` has two named `Id` in C# and is `ORM028`, as it is in a
    `select`. `returning` gives no other name: return the reference, `{ p.id; p.author }`, and read `Author.Id`.

<!-- example:uses user, post -->
```goql
mutation publish_post(id: Uuid) {
  update Post p
  where p.id == id
  set { p.status = "published" }
  returning one { p.title; p.author }
}

mutation drop_drafts() {
  delete Post p
  where p.status == "draft"
  returning p.author.id
}
```

```csharp
PublishPostResult? post = await session.PublishPost(id);   // post.Author is a UserKey
IReadOnlyList<Guid> authors = await session.DropDrafts();
```

In a `with` binding, an `insert` without `returning` still binds the primary key of the written row (`p.author = u`).

An `update` or a `delete` may change several rows, one, or none. Without more, `returning` gives **every row that changed**, in an
`IReadOnlyList<T>` that is empty when none matched and whose order is not promised. `returning one` gives the row or `null`:

<!-- example:uses user -->
```goql
mutation change_email(id: Uuid, email: String) {
  update User u
  where u.id == id
  set { u.email = email }
  returning one u
}

mutation forget_users(before: DateTime) {
  delete User u
  where u.created_at < before
  returning u.id
}
```

```csharp
User? user = await session.ChangeEmail(id, "ada@example.org");
IReadOnlyList<Guid> forgotten = await session.ForgetUsers(limit);
```

- The build proves that `one` is one row at most, by a key or a `take 1`, as for a query
  ([one row at most](queries.md#one-row-at-most-select-one)). Without a proof it is `ORM707`.
- `null` means that no row matched. Not finding the row is an ordinary result, so the call does not fail and a transaction of the
  caller can commit.
- `returning one u.nickname` of an optional member is a build error (`ORM150`), because `null` would not say whether the row was
  there. Write `returning one { u.nickname }`.

An `insert` and an `update … matched by` take no `one` (`ORM708`): they say by themselves how many rows they give. On `else discard` and
`else update … if` (without `else keep`) the row may not be there, so the result is nullable too.

An `insert` with `returning`, without `else`, with `else keep`, or with an unconditional `else update`, always gives a row, so its result is not nullable.

## Upsert (`matched by … else`)

A write by a key comes from one of two sides: an `insert` that may meet a row, or an `update` that may meet none. The
command says what is tried, `matched by` how a row is recognised, and `else` what happens otherwise:

<!-- example:goql
entity Page {
  id: Int @primary;
  path: String @unique;
  first_visit: DateTime;
  last_visit: DateTime;
  visits: Int;
}

entity Reading {
  id: Int @primary;
  seen_at: DateTime;
  value: Decimal;
}
-->
```goodbql
# An insert that may meet a row: count the visit and keep the first one.
mutation visit_page(id: Int, path: String, at: DateTime) {
  insert Page p matched by p.path {
    p.id = id
    p.path = path
    p.first_visit = at
    p.last_visit = at
    p.visits = 1
  } else update same except p.first_visit {
    p.visits += 1
  }
  returning p
}

# Only what is newer; otherwise the stored row comes back untouched.
mutation record_reading(id: Int, seen_at: DateTime, value: Decimal) {
  insert Reading r matched by r.id {
    r.id = id
    r.seen_at = seen_at
    r.value = value
  } else update same if r.seen_at <= seen_at
    else keep
  returning r
}

# An update that may meet none.
mutation touch_page(id: Int, path: String, at: DateTime) {
  update Page p matched by p.path == path {
    p.last_visit = at
    p.visits += 1
  } else insert same {
    p.id = id
    p.first_visit = at
    p.visits = 1
  }
  returning p
}
```

Both sides compile to **one statement** (`INSERT … ON CONFLICT … DO UPDATE` / `DO NOTHING`), atomic, in one round trip —
never an `update` followed by an `insert` — so two sessions over the same key do not lose each other's changes or race
between statements. Nothing is read before the write.

With a second `unique` constraint, two sessions that insert the **same new row** together can fail on PostgreSQL with a
unique violation (`23505`) on the other key, because `ON CONFLICT` watches only the key `matched by` names. Run the call
again: the row is there by then, and the call succeeds. Inside a transaction of yours, dispose it and run the whole unit
of work again. Goodb does not retry by itself. `insert … { … } else discard`, without `matched by`, watches every key.

### What may meet a row (`insert … matched by … else`)

- **Key (`matched by`)**: names the primary key, one unique constraint, or the members of a
  [partial unique index](types-and-constraints.md#partial-unique-indexes) or of a `unique` with
  [`distinct_nulls: false`](#a-key-that-may-be-missing), in any order; a reference stands for its foreign key, and
  `s.room.id` for the column of that part
  (`ORM090`). `matched by` is written also for the primary key. Only `else discard` goes without it, and then means any
  unique key; `else keep` or `else update` without `matched by`, and `matched by` without `else`, are `ORM590`.
- **`where` after `matched by`**: picks between two partial unique indexes over the same members (`ORM512`). It matches
  the condition of the index (`ORM511`), and a non-partial key takes none (`ORM514`). With one partial index, leave it
  out: the build writes it. An index over the one `Int` or `Long` key with other members is no target (`ORM093`) on
  SQLite; a project for [PostgreSQL alone](custom-types-and-database-features.md#a-schema-that-runs-on-postgresql-alone) takes it.
- **`else discard`**: leaves the existing row untouched and returns `null` (or omits the row in a list). Without
  `matched by`, it watches any unique key (and on PostgreSQL, any non-deferrable exclusion constraint: a
  [`postgres::no_overlap`](types-and-constraints.md#periods-that-do-not-overlap), or an `EXCLUDE USING gist` added in
  `postgres::sql`, though not a deferrable one). Violations of `NOT NULL`, checks, or
  foreign keys still fail.
- **`else keep`**: leaves the existing row untouched and returns it (the second statement of the batch, in the same round
  trip). Requires `returning` or a `with` binding (`ORM581`). Does not increment `@concurrency`. Over a list, optional
  target members (unless the `unique` says `distinct_nulls: false`) and partial unique indexes are refused (`ORM582`).
- **`else update`**: every block is whole. Write `same` to copy the `insert` assignments (excluding primary key members,
  `matched by` members, and `overwrite` assignments); an assignment in `{ … }` wins over the copied one, and
  `except alias.member, …` leaves a copied member out (`ORM591` for a member not copied or assigned in the block). Neither
  `same` nor `{ … }`, or a `same` that leaves nothing, is `ORM059`.
- **In `else update` and `if`**: the alias is the **stored** row; parameters and the list item are what comes. `=` takes
  what it takes in `set`, `+=` and `-=` change the stored value, and `??=` fills a missing one. Assigning a `matched by`
  member is `ORM091`; assigning a primary key member is `ORM592`. Defaults do not touch the row; a counted `@concurrency`
  member gets 1 more; `overwrite` and `@generated` are refused; the alias cannot be `excluded` (`ORM093`).
- **Condition (`if`)**: takes members of the row, parameters, list item members, `session.x`, and literals — no other
  entity, no subquery, no aggregate (`ORM093`), and it must read the stored row (`ORM594`). When `if` does not hold, the
  row stays completely untouched: no value changes, no `@concurrency` bump, no `UPDATE` trigger fires. **A comparison with
  a missing (`NULL`) value does not hold**; write `r.seen_at is null || r.seen_at <= seen_at` if a missing stored value
  should be replaced. What the method returns when refused is chosen by the trailing `else keep` or `else discard`
  (default: `else discard`).
- **Generated keys**: `matched by` on a `@generated` primary key without `overwrite` can never meet a row (`ORM160`). On
  another unique key it works as usual and `returning` gives the stored key (on PostgreSQL a conflicting row still
  consumes a sequence value).
- **Rights and locking (PostgreSQL)**: both `insert … else update` and `update … else insert` execute
  `INSERT … ON CONFLICT DO UPDATE`, so the database role needs **both `INSERT` and `UPDATE` rights** (and `for: "insert"`
  and `for: "update"` policies both apply), even when the row already exists. When `if` does not hold, PostgreSQL still
  locks the conflicting row for the duration of the transaction.

### A Key That May Be Missing

A [`unique` with `distinct_nulls: false`](types-and-constraints.md#nulls-that-are-the-same) takes two missing values for one, and
`matched by` follows it: a missing value meets the row whose member is missing.

```goql
module canteen

entity Menu {
  id: Uuid @primary
  room_id: Uuid?
  week: Date
  meals: String

  rules {
    unique(room_id, week, distinct_nulls: false)
  }
}

# Without a room, it is the menu of the whole house, and there is one for each week.
mutation save_menu(id: Uuid, room_id: Uuid?, week: Date, meals: String) {
  update Menu m matched by m.room_id == room_id, m.week == week {
    m.meals = meals
  } else insert same {
    m.id = id
  }
}
```

- **A `null` passed by mistake changes the row that has none.** Nothing stops it: the `unique` says that this is the row.
- Every form above takes it, also over a list, where two items without the member are
  [one key twice](#a-key-twice-in-a-list). A list with `else update` or `else keep` has to assign every member of the key:
  write `m.room_id = null` for none (`ORM582`).
- Only `matched by` does so. In a `where`, `m.room_id == room_id` with a missing value matches no row, and over a `unique`
  without `distinct_nulls: false` a missing value meets none.
- Declare no other key over the same members. `matched by` names that one, the constraint or the partial index without
  `distinct_nulls: false`, and a missing value then depends on the database: an `insert` meets the row without one on PostgreSQL,
  and is refused by the index with `distinct_nulls: false` on SQLite. `where` picks between partial ones. The build warns of a
  key that the one with `distinct_nulls: false` makes needless (`ORM705`), except in a project for PostgreSQL alone.

### What may meet none (`update … matched by … else insert`)

- `matched by` gives the key values with `==` alone (`p.path == path, …`, plus optional `where` for a partial index); the
  new row gets its key from there. `update … matched by` without `else insert`, or over a list, is `ORM590`. So is a
  key value that may be missing (`null`, a `name: Type?`, an optional member of a record, an optional `with` value): a
  missing value meets no row, and each call would insert one more. Over a `unique` with
  [`distinct_nulls: false`](#a-key-that-may-be-missing) the value of an optional member may be missing. A computed value (`a ?? b`, a function) is not judged.
- A reference in the key is compared whole with its key (`m.team == team`, with `team: Team`) or by the own parts that
  the key has (`m.team.id == team_id`; `t.seat.zone == zone, t.seat.number == number`). A part that the key leaves out,
  as in `unique(seat.zone)`, is assigned in `else insert`.
- The `where` of a partial index only chooses the index: it does not filter the row that is updated. A new row that does
  not satisfy it stays outside the index, so the next call does not meet it and inserts another. Assign in `else insert`
  the members that the `where` reads.
- `else insert same` copies the `=` assignments of the `update` block. A `+=`, `-=`, `??=`, map-key update, or value
  reading the stored row has no meaning in a new row (`ORM593`) until `{ … }` assigns it or `except` names it.
- Every required member without a default must have a value for the new row, **even when the row nearly always exists**:
  both PostgreSQL and SQLite validate the proposed new row first.
- `else insert` takes no `if`, `keep`, or `discard` (`ORM594`); write conditional updates from the `insert` side.

### What the method gives

| When the row exists | The row | One row (`returning`) | A list (`returning`) |
| --- | --- | --- | --- |
| `else keep` | stays | stored row | stored row |
| `else discard` | stays | `null` | omitted |
| `else update` / `update … else insert` | changes | changed row | changed row |
| `else update if …`, refused | stays | by trailing `else` (`null` or stored row) | by trailing `else` (omitted or stored row) |

Without `returning`, every form returns `ValueTask<int>`, the number of rows written (`1` for a plain `insert` or `else update`, `1` or `0` for `else discard` or `else update if …`); a row that stayed is not counted. What may be
`null` is refused in a `with` binding (`ORM092`) and for `returning` of a single optional member (`ORM093`). The previous
row (`old`) is not available (`ORM093`). The new words (`matched`, `same`, `except`, `keep`, `discard`) are keywords only
in these clauses and stay usable as names of members, parameters, and aliases.

## Records As Parameters

A `record` is a type with members and no table, key or life of its own. It is declared at the level of a module, and a
mutation takes one, or a list of them, as a parameter:

<!-- example:define venue_shift goql
entity Venue {
  tenant_id: Uuid;
  id: Uuid;

  rules {
    primary(tenant_id, id);
  }
}

entity VenueShift {
  tenant_id: Uuid;
  id: Uuid;
  venue: Venue by (tenant_id shared, id);
  name: String;
  starts_at: Time;
  ends_at: Time?;

  rules {
    primary(tenant_id, id);
  }
}
-->

<!-- example:define new_shift goql
record NewShift {
  id: Uuid;
  name: String;
  starts_at: Time;
  ends_at: Time?;
}
-->

<!-- example:uses venue_shift -->
```goql
record NewShift {
  id: Uuid
  name: String
  starts_at: Time
  ends_at: Time?
}

mutation add_shift(tenant_id: Uuid, venue: Venue, shift: NewShift) {
  insert VenueShift s {
    s.tenant_id = tenant_id
    s.id = shift.id
    s.venue = venue
    s.name = shift.name
    s.starts_at = shift.starts_at
    s.ends_at = shift.ends_at
  }
}
```

`NewShift` is a `sealed partial record` of C# (`public`, or as `GoodbAccessibility` says), and `shift: NewShift` takes one. `shift.member` is written wherever a
parameter of the type of that member can be. A member that holds a reference to an entity with a composite key is that key
(`venue: VenueKey`), and is written whole. The record itself is no value (`ORM441`), a member it does not have is `ORM444`,
and a query takes no record but as a [collection of records](references-and-collections.md#collections-with-a-table-of-their-own) does.

## An Insert From A List

`from item in list` writes one row for each item of a parameter of type `List<Record>`:

<!-- example:uses venue_shift, new_shift -->
```goql
mutation add_shifts(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
  insert VenueShift s from row in shifts {
    s.tenant_id = tenant_id
    s.id = row.id
    s.venue = venue
    s.name = row.name
    s.starts_at = row.starts_at
    s.ends_at = row.ends_at
  }
}
```

It is **one statement**, whose text does not change with the number of items: PostgreSQL reads one array for each member
that is used (`unnest`), and SQLite one JSON array (`json_each`). Everything a plain `insert` fills is filled, and either
every row is written or none.

- Without `returning` the method gives `ValueTask<int>`, the number of rows written. With `returning` it gives
  `ValueTask<IReadOnlyList<T>>`. Without `order by`, **the order of its rows is not promised**: take the key, or whatever
  tells which item a row came from, along. Append `order by row` (using the alias of the item) after `returning` to get
  the rows in the exact order of the input list:

  <!-- example:uses venue_shift, new_shift -->
  ```goql
  mutation add_shifts_ordered(tenant_id: Uuid, venue: Venue, shifts: List<NewShift>) {
    insert VenueShift s from row in shifts {
      s.tenant_id = tenant_id
      s.id = row.id
      s.venue = venue
      s.name = row.name
      s.starts_at = row.starts_at
    }
    returning s
    order by row
  }
  ```

  - Only the bare alias of the item is accepted — no member, direction, or second item (`ORM578`). `order by` without
    `from … in` or without `returning` is `ORM579`; an entity without a primary key is `ORM580`.
  - Goodb matches rows to items using the primary key (computed once in a materialized CTE for defaults, ordered by the
    identity column for `@generated` without calling `nextval`), or by the `matched by` target for `else update` / `else keep`,
    without requiring the key in `returning`. On SQLite, `order by row` inserts one row at a time inside a transaction or
    savepoint so the order holds by construction and a failure at any item leaves nothing.
  - With `else discard` (or `else update … if …` without `else keep`) and `order by row`, discarded items produce no row
    and the remaining rows keep their relative order (position *i* of the result is no longer item *i*).
  - If a trigger replaces the key so that a written row matches no input item, the method throws `InvalidOperationException`
    and forbids committing an active session transaction.
  - The statement runs once when the call is awaited — ignoring the returned list still writes the rows, and enumerating
    it twice never writes again.
- An empty list writes nothing and sends nothing. A null list or item throws `ArgumentNullException`.
- A position that an insert computes (`index:`) follows the order of the list, for each owner, after the positions the
  owner has. Two inserts at once may take the same positions, as two plain inserts may; a `unique` over the owner and
  the position refuses the second, whole.
- A reference that shares members of the row and gets a key of another owner refuses the whole statement
  (`SharedPartMismatchException`).
- `matched by … else` (`else discard`, `else keep`, `else update`) applies to each item. In `else update`, `row.name` is
  the value that the item would have written, so the insert has to assign that member as it is to a column of its type,
  and a reference that shares members of the row is not read (`ORM445`). One key twice in the list with `else update`
  throws [`DuplicateKeyInListException`](#a-key-twice-in-a-list) on both databases and writes nothing — with `if` too,
  because the statement checks items per key itself. With `else keep`, or with `else update` and `order by row`, a
  target with an optional member (unless the `unique` says `distinct_nulls: false`) or a partial unique index is refused (`ORM582`).
- After a `with` binding, a list is inserted after its parent. A binding does not hold many rows (`ORM443`). Before the last
  command of a mutation, what the list returns is dropped.
- `from … in` takes nothing but a parameter that is a list of records (`ORM442`): a list of plain values is not one. It is
  not written in a migration, does not write a collection with `table:`, and reads at most 64 members (`ORM443`).

### A Key Twice In A List

```csharp
try
{
    await session.SaveShifts(tenantId, venue, shifts);
}
catch (DuplicateKeyInListException duplicate)
{
    // duplicate.Entity "roster.Shift", duplicate.Members ["id"]
    // duplicate.Position is the 0-based index of the second item with that key, or null when not reported
    // duplicate.InnerException holds the provider failure
}
```

Every `insert … from … in … matched by … else update` (with or without `if`, with or without `returning`, with or
without `order by row`, with `else discard` or `else keep`, and over a partial unique index) throws
`DuplicateKeyInListException` when two items of the list share the conflict key, leaving nothing of the statement
written — also inside a batch, an `atomic` block, or a transaction of the caller. The message names the entity, the
members that `matched by` names, the list parameter, and the position when known, and never includes any key value.

- `Position` is set whenever the database reports it at no extra cost (always on SQLite, and on PostgreSQL whenever the
  statement checks duplicates itself, as with `if`); when PostgreSQL raises `21000` directly on an unconditional
  `else update`, `Position` is `null`.
- A plain `insert` from a list (without `else update`) meets the unique constraint of the table as usual and keeps the
  exception of the provider (`PostgresException` `23505` / `SqliteException` `19`). `else discard` and `else keep`
  without `else update` still accept repeated keys in the list.

### What it costs

Measured on one machine (arm64, 4 cores, the server in a local container), each way in a transaction that is rolled
back (`InsertManyRows` in the two benchmark projects):

| Rows | PostgreSQL, list | PostgreSQL, loop | SQLite, list | SQLite, loop |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 0.50 ms | 0.22 ms | 0.12 ms | 0.07 ms |
| 100 | 0.99 ms | 12 ms | 0.42 ms | 1.6 ms |
| 10 000 | 46 ms | 1 121 ms | 42 ms | 155 ms |

A list of one row costs more than a plain insert, about twice on either database. So:

- **Where there is always one row, write a plain `insert`**, with the values or a record as its parameter.
- **Where the caller has a collection** (an import, the lines of an order), write the insert from a list, also if it often
  holds one item. It is one statement and one round trip however many rows it writes, all or none of them; a loop of
  plain inserts costs a round trip for each row, and keeps them together only inside a transaction.

## Several Commands And `atomic`

A mutation runs its commands in the order they are written, and gives what the last one gives. A command before the last
that no `with` binds runs, and what it returns is dropped. An `insert` there that writes no row, as under a trigger that
suppresses it, throws `InvalidOperationException`, because nobody would see its count; `else discard` and
`else update … if` may write none. As the last command it gives `0`.

**Several commands are not all or nothing by themselves.** Outside a transaction, what one of them wrote may stay when a
later one fails. `atomic { … }` says which commands are all or nothing:

<!-- example:goql
entity Audit {
  id: Long @primary @generated;
  note: String;
}

entity Order {
  id: Uuid @primary;
}

entity Item {
  id: Uuid @primary;
  order: Order;
}

entity Seat {
  id: Uuid @primary;
  taken: Bool;
}

entity Reservation {
  id: Long @primary @generated;
  seat: Seat;
}
-->
<!-- example:allow-warning ORM585 -->
```goql
mutation place_order(id: Uuid, item: Uuid, note: String) {
  insert Audit a { a.note = note }   # commits on its own when the caller has no transaction

  atomic {                           # the same as atomic(mode: "transaction")
    with o = (insert Order x { x.id = id })
    insert Item i { i.id = item; i.order = o }
  }
}

mutation try_reserve(id: Uuid) {
  atomic(mode: "checkpoint") {       # needs a transaction of the caller; undoes the block alone
    update Seat s where s.id == id set { s.taken = true }
    insert Reservation r { r.seat.id = id }
  }
}
```

- The block gives what its last command gives, and is the result of the mutation when it is the last thing in it.
  `with total = atomic { … }` binds that value.
- A name bound inside a block is not seen after it, and no name is declared twice in a mutation.
- There is no `on failure`: a failure always leaves the mutation as an exception. So a block in a block is refused
  (`ORM541`), as is a block in a query (`ORM542`), one that does not end in a command (`ORM543`) and a mode other than
  `"transaction"` or `"checkpoint"` (`ORM540`).
- `atomic` is a word only where a command starts and `{` or `(` follows it: a parameter, a member, a function or an alias
  of that name is read as before.
- **`ORM585` (warning):** a mutation with more than one write command that are not all in one `atomic` block warns when
  they cannot be sent in one round trip on PostgreSQL (for example because a later command needs a `@generated` or
  `@default(f())` key from an earlier `with`), or for any multi-command write mutation in a project whose
  `GoodbDatabases` is `Sqlite` alone. The warning names the first command that would stay and appears even if the caller always opens a
  transaction, since the build cannot see it; wrap the commands in `atomic { … }` (which costs nothing inside a transaction
  of the session), or leave it on purpose with `<NoWarn>$(NoWarn);ORM585</NoWarn>` in the project file. A single command
  never warns, even when Goodb makes several statements of it, nor does a mutation containing `atomic(mode: "checkpoint")`
  (which already refuses running outside a transaction).

What each mode sends and what a failure leaves is in
[Sessions And Transactions](sessions-and-transactions.md#all-or-nothing-atomic).

## With Value Flow

`with` binds the result of a command so that a later one can use it:

<!-- example:uses user, post -->
```goql
mutation create_user_with_post(
  uid: Uuid, email: String, created_at: DateTime, pid: Uuid, title: String) {
  atomic {
    with u = (insert User x {
      x.id = uid
      x.email = email
      x.created_at = created_at
    })
    insert Post p {
      p.id = pid
      p.title = title
      p.status = "draft"
      p.author = u
    }
    returning p.id
  }
}
```

A binding holds **one value**, and the build checks that the value fits each member it is assigned to:

| The binding's command | The value |
| --- | --- |
| `insert` without `returning` | The primary key of the new row |
| `returning x.member` of an `insert`, `returning one x.member` of an `update` or a `delete` | That member, or that part of a reference (`x.author.id`) |
| The same with a reference, as `returning one x.author` | Its key, as an `insert` of the other entity gives it. Of a reference `by` another key it is `ORM045`: bind a part |
| `update` or `delete` without `returning` | The number of affected rows (`Int`) |
| `returning x`, `returning { ... }`, or the list of an `update` or a `delete` without `one` | None: build error `ORM045` |

`ORM044` refuses a value of another type than the member; a nullable value for a required member; and, for a reference, an
affected-row count or the key of another entity than the one the reference points to. A binding does not give access to fields,
so `a.id` is not a value: write `returning x.id` in the binding.

A later statement needs the value, so an `update` or a `delete` with `returning one` in a binding that matches no row is an error:
the method throws `InvalidOperationException`, and the block around it is undone. Without a block, what the commands before
it wrote stays; in a transaction of the session, the transaction can no longer be committed. The last statement of the
mutation follows [Returning](#returning): without a row it gives `null`, and what the bindings wrote is kept.

## Refreshing A Materialized View

A [`@materialized` view](queries.md#views-that-keep-their-rows-materialized) shows the rows of its last `refresh`, which is a statement
of a mutation:

```goql
module sales

entity Sale {
  id: Uuid @primary
  shop: Int
  amount: Decimal
}

@materialized
view ShopTotal {
  from s in Sale
  group s by s.shop into g
  select { g.shop; total = sum(from s in g select s.amount) }

  rules {
    primary(shop)
  }
}

mutation refresh_shop_totals() {
  refresh ShopTotal
}

mutation refresh_beside_readers() {
  refresh ShopTotal concurrently
}

mutation forget_sale(id: Uuid) {
  atomic {
    delete Sale s where s.id == id
    refresh ShopTotal
  }
}
```

| | Who reads the view meanwhile | Another `refresh` | Needs |
| --- | --- | --- | --- |
| `refresh View` | Waits, until the transaction ends (`ACCESS EXCLUSIVE`) | Waits | Nothing |
| `refresh View concurrently` | Reads the former rows (`EXCLUSIVE`) | Waits | A `primary`, or a `unique` without `where:`, in the `rules` of the view (`ORM697`) |

- It sees what the statements before it wrote, and what is rolled back brings the former rows back. The lock is held until the
  transaction ends, so write `refresh` last.
- **It counts no rows.** A mutation with nothing else returns a `ValueTask` without a value. Beside other commands it adds nothing: the last command that
  is no `refresh` gives the result.
- A `refresh` counts as a write for [`ORM585`](#several-commands-and-atomic): one that fails leaves what an earlier round trip wrote.
- **On SQLite nothing is sent**: the view always shows the present rows. The mutation works all the same.
- A migration has no `refresh`: it makes the view with its rows.
- `refresh` and `concurrently` are words only there. They are free as names everywhere else.

**The role of the application** may refresh only a view that it owns. From PostgreSQL 17 on, the owner can let it:

```sql
GRANT MAINTAIN ON "sales"."shop_total" TO app;
```

Goodb writes no such `GRANT`. On PostgreSQL 15 and 16 the owner of the view has to run the `refresh`, or a function of yours with
`SECURITY DEFINER` does.

## Calling A Function That Gives Nothing

A [function of the database](custom-types-and-database-features.md#functions-of-the-database) that is declared without a type gives
nothing, and its call is a statement of a mutation, as `f(…)` or `module.f(…)`:

```goql
module bank

function lock_key(key: Long) = postgres::"pg_catalog.pg_advisory_xact_lock", sqlite::"lock_key"
function notify(channel: String, text: String) = postgres::"pg_notify", sqlite::"notify"

entity Account {
  id: Long @primary
  balance: Decimal
}

mutation charge(id: Long, amount: Decimal) {
  atomic {
    lock_key(id)
    update Account a where a.id == id && a.balance >= amount set { a.balance = a.balance - amount }
  }
}

mutation tell(text: String) {
  notify("accounts", text)
}
```

`charge` takes the lock of the account until its transaction ends. Another `charge` of the same account waits at `lock_key`, and its
`update` then sees what the first one wrote.

- It runs at its place, as a statement of its own. What the database gives for it is not read, whether it is `void`, a value or rows.
- **It counts no rows.** A mutation that has only calls returns a `ValueTask` without a value (`Tell`). Beside other commands a call adds nothing:
  the last command that gives something gives the result (`Charge` gives the count of the `update`).
- An argument is a parameter, a session value, a name of a `with`, a literal, `now()` or a call that gives a value, held to its
  parameter as in every call (`ORM373`).
- It counts as a write for [`ORM585`](#several-commands-and-atomic). What the function raises is the exception of the driver, and the
  transaction can no longer be committed.
- It is no value: in a condition, a `select`, an argument, a `with` or a query it is `ORM374`. And a function that gives a value is no
  statement: alone it is `ORM374` too.
- A migration calls such a function in a `sql` block, which needs no declaration.

### A Lock Until The Transaction Ends

`pg_advisory_xact_lock` and `pg_advisory_xact_lock_shared` of PostgreSQL hold a lock until the transaction ends. Without a transaction the lock would be gone
before the next statement, so a mutation that calls one of them **throws `InvalidOperationException` before it sends anything**, unless the call is in an `atomic`
or the session has a transaction: one of `BeginTransactionAsync`, or the one that came with the connection.

- The block has to hold what the lock protects too: what comes after an `atomic` runs when the lock is gone, and nothing tells it.
- **A null key takes no lock, and is no error.** Declare the key `Long`, not `Long?`.
- Goodb knows the two by the name in the declaration. It does not see a function of yours that takes the lock inside: call that one
  in an `atomic` yourself.
- Under `REPEATABLE READ` the `update` after the lock can fail with `40001`: what the transaction reads is older than the lock.

SQLite has one writer at a time and needs no such lock, but the call is not skipped. Your program registers a function that does
nothing, and nothing asks for a transaction there:

```csharp
ConfigureConnection = connection =>
    connection.CreateFunction("lock_key", (long key) => (string?)null),
```
