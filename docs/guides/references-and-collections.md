# References And Collections

To-one references, foreign-key delete rules, composite and shared-member keys, entity collections, value collections, and collection tables.

## References

A single reference is written as the target entity type, with `?` when it may be missing:

<!-- example:define user goql
entity User {
  id: Uuid @primary;
  email: String;
}
-->

<!-- example:name post_refs -->
<!-- example:uses user -->
```goql
entity Post {
  id: Uuid @primary
  author: User
  reviewer: User?
}
```

The generated entity holds the typed key of the target, not the target itself and not a raw `<Ref>Id`: `UserKey Author`
and `UserKey? Reviewer` (with `post.Author.Id`), or `<Entity>By<Parts>` for an alternate unique key. To read the target,
a query names what it needs of it, and gets it in the same round trip:

<!-- example:uses user, post_refs -->
```goql
query posts_with_author() {
  from p in Post
  where p.author.email != ""
  select p { id; author: { email } }
}
```

### Foreign Keys

A single reference is a foreign key on both databases, named `{table}_{column}_fkey` (with one `_{column}` for each column
of a composite key), such as `article_writer_id_fkey` (a name over 63 bytes, the limit of PostgreSQL, keeps its beginning
and ends in a hash). `@foreign_key(name: "…")` after the type, or after `by (…)`, gives it another name, used exactly as it is
written: `writer: Author @foreign_key(name: "fk_article_writer")`. The name, of 63 bytes at most unless the project is of SQLite alone, is all that it takes (`ORM625`): the columns and
the target are those of the reference. It is refused on a value or a collection (`ORM626`) and in an `external entity`
(`ORM627`), and two constraints of one table may not have one name (`ORM032`). The column has the type of the key. Without `@when_deleted`, a write that refers to a row that does
not exist fails, and so does the delete of a row that is referred to (the default rule, `NO ACTION`).

`@when_deleted(delete)`, `@when_deleted(null)`, and `@when_deleted(restrict)` choose the `ON DELETE` rule of the foreign key:

<!-- example:goql
entity Account {
  id: Uuid @primary;
}

entity Lead {
  id: Uuid @primary;
}

entity Plan {
  id: Uuid @primary;
}
-->
```goql
entity Contract {
  id: Uuid @primary
  account: Account @when_deleted(delete)   # ON DELETE CASCADE: deleting the account deletes its contracts
  lead: Lead? @when_deleted(null)          # ON DELETE SET NULL: deleting the lead clears lead_id
  plan: Plan @when_deleted(restrict)       # ON DELETE RESTRICT: deleting the plan is refused immediately
}
```

- **Where it goes.** Only on a to-one reference that produces a foreign key (including in an `abstract entity`, in a
  `trait`, and pointing to an `external entity`). It is refused on value members, collections, `external entity` members,
  and with any word other than `delete`, `null`, or `restrict` (`ORM595`). It takes no database prefix and cannot be repeated (`ORM107`).
- **`null` requirements.** `@when_deleted(null)` requires an optional reference (`Target?`), and none of the columns cleared on delete
  may be part of the primary key (`ORM596`).
- **Shared columns.** For a [reference that shares columns of its owner](#references-that-share-members-of-the-owner)
  (`Lead? by (tenant_id shared, id)`):
  - `@when_deleted(delete)` emits `ON DELETE CASCADE` on both PostgreSQL and SQLite with no restriction.
  - `@when_deleted(restrict)` emits `ON DELETE RESTRICT` on both PostgreSQL and SQLite with no restriction.
  - `@when_deleted(null)` emits `ON DELETE SET NULL ("lead_id")` (PostgreSQL 15+), clearing only the reference's own columns
    (or, when every part is shared, the optional shared owner columns) while keeping required shared owner columns intact.
    Because SQLite has no column-scoped `SET NULL`, it is `ORM597` unless the project sets `<GoodbDatabases>PostgreSql</GoodbDatabases>`
    (plain `ON DELETE SET NULL` works on both databases when every column of the foreign key is cleared).
- **What the database does by itself.** Cascade and set-null actions are executed by the database engine, outside Goodb's
  generated queries and mutations:
  - **Row-level security policies do not hold it.** On PostgreSQL, `ON DELETE CASCADE` and `ON DELETE SET NULL` bypass
    `postgres::policy` (including `force: true`): deleting a parent row deletes or nulls referencing rows even when a
    policy hides them from the current session.
  - **A counted `@concurrency` member does not count.** `ON DELETE SET NULL` updates referencing rows without incrementing
    their `@concurrency` version.
  - **Affected row count is only the deleted table.** A `delete` mutation returns the number of rows removed from its own
    table, not cascaded or nulled children.
  - **Triggers run.** Database `AFTER DELETE` and `AFTER UPDATE` triggers on referencing tables fire when rows are cascaded
    or nulled.
  - **An index over the reference matters for speed.** Deleting a referenced row looks up referencing rows by the foreign
    key columns. Without an index (`account: Account @index @when_deleted(delete)`), both PostgreSQL and SQLite scan the
    referencing table on every parent delete.
  - **Migration `delete` data statements on SQLite.** SQLite migrations run with `PRAGMA foreign_keys = OFF` (needed for
    table rebuilds), so a `.goml` `delete` data statement in a migration does not fire `ON DELETE CASCADE` or
    `ON DELETE SET NULL`; the foreign key check before commit refuses orphaned children (`ORM244`). Delete or clear child
    rows explicitly before deleting parents in SQLite migrations. On PostgreSQL, `ON DELETE` actions run as normal during
    migration `delete` statements.

`@checked_at(commit)` has the foreign key checked at the end of the transaction, and not by each statement. Two entities
may then need each other, when both rows are written in one transaction:

```goql
entity Team {
  id: Uuid @primary
  captain: Player @checked_at(commit)   # DEFERRABLE INITIALLY DEFERRED
}

entity Player {
  id: Uuid @primary
  team: Team
}

mutation found_team(team: Uuid, captain: Uuid) {
  atomic {
    insert Team t { t.id = team; t.captain.id = captain }
    insert Player p { p.id = captain; p.team.id = team }
  }
}
```

- **Where it goes.** Where `@when_deleted` does, in any order with it, on both databases. `commit` is its only word, and
  an `external entity` does not take it (`ORM684`). It takes no database prefix and cannot be repeated (`ORM107`).
- **With `@when_deleted`.** `delete` and `null` act at once, as without it. `restrict` is always checked at once, so the
  two together are `ORM685`. Without `@when_deleted`, the delete of a row that is referred to is refused at the commit,
  unless by then nothing refers to it.
- **Where the failure comes.** At the commit: [what `CommitAsync` throws, and what is
  left](sessions-and-transactions.md#a-commit-that-the-database-refuses). Without a transaction each statement is one,
  and fails itself. So write rows that need each other in a
  [transaction](sessions-and-transactions.md#several-units-one-transaction) or in an
  [`atomic`](sessions-and-transactions.md#all-or-nothing-atomic) block: two commands of a mutation without one are not
  promised to be one transaction, and on SQLite they are two.
- **A `unique` does not take it.** SQLite has no such thing, and PostgreSQL lets no `matched by` use one.

A reference holds the key of its target, so a single reference to an entity without a key is a build error (`ORM166`): mark a
member of the target with `@primary`, or declare a value member instead. A reference to an abstract entity is an error too (`ORM096`).

- **No index on PostgreSQL.** PostgreSQL does not index the referencing column by itself, and Goodb does not create the
  index. Without it, a filter by the reference, a collection read, and the delete of a referenced row scan the table.
  Say it where that matters: `writer: User @index`, or [`index(writer, …)`](types-and-constraints.md#indexes) in the
  `rules` block of the entity.
- **References in both directions.** An entity may refer to itself, and two entities to each other. The constraints are
  checked by each statement, so where two rows need each other there are two ways. Give one of the two references
  `@checked_at(commit)`: both may be required, and one transaction inserts first the row that has it and then the other,
  or deletes them in the opposite order. Or make one of them optional (`Team?`): insert that row first without it, then
  set it. Deleting them needs the same step the other way round. A row with a required reference to its own entity can
  only be inserted referring to itself or to a row that is already there, unless the reference has
  `@checked_at(commit)`.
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

Changing `@checked_at` alone alters the key on PostgreSQL, which reads no row (`ALTER CONSTRAINT`), and rebuilds the
table on SQLite. PostgreSQL then keeps an `ON DELETE` that only the database has.

- **PostgreSQL locks.** Adding a foreign key (`ALTER TABLE … ADD CONSTRAINT … FOREIGN KEY`) takes `SHARE ROW EXCLUSIVE` on
  both the referencing and referenced tables while PostgreSQL scans every row to validate the constraint, blocking concurrent
  writes to both tables. Changing a rule first runs `DROP CONSTRAINT` (which takes `ACCESS EXCLUSIVE`, blocking reads and
  writes until the migration transaction commits) and then validates the recreated foreign key in the same transaction. On a
  large busy table, use a `declare { … } run { postgres::sql { … } }` migration that adds the replacement constraint
  `NOT VALID`, runs `ALTER TABLE … VALIDATE CONSTRAINT` (which takes only `SHARE UPDATE EXCLUSIVE`), and drops the old key.
- **SQLite.** Adding a new single-column reference with `@when_deleted` runs in place
  (`ADD COLUMN … REFERENCES … ON DELETE …`) and can be scripted. Changing `@when_deleted` or `@checked_at` on an
  existing reference rebuilds the table (`apply` runs with `PRAGMA foreign_keys = OFF`, preserving every child row;
  `script` refuses the rebuild with `ORM243`).

A database that was taken over by [`baseline`](existing-databases.md#migrations-the-baseline) may lack a foreign key
that the schema has (or have a different `ON DELETE` rule or time of its check on a reference or collection table):
`baseline` lists it, and no migration adds it later. When the database lacks any declared foreign key (with or without
`@when_deleted`, collection tables included), `status` reports `Diverged` (`ORM645`); when an existing foreign key has a
different `ON DELETE` rule, time of its check or referenced key than declared, `status` reports `Diverged` (`ORM598`).
Both print the SQL statement (PostgreSQL `ALTER TABLE …`) or SQLite rebuild instructions (run
`PRAGMA foreign_keys = OFF` before `BEGIN`, rebuild the table inside the transaction with the printed clause, run
`PRAGMA foreign_key_check`, `COMMIT`, and run `PRAGMA foreign_keys = ON` after `COMMIT`, because SQLite ignores
`PRAGMA foreign_keys` inside a transaction) using the names of that database so you can add or replace the foreign key
directly and bring `status` back to `UpToDate`. Where the schema declares no delete rule and the database already has
one (such as `ON DELETE CASCADE` on an adopted database), or no `@checked_at(commit)` and the database has
`DEFERRABLE INITIALLY DEFERRED`, `status` emits at most a remark and never fails.

### References To A Composite Key

A reference to an entity with `primary(a, b)` in its `rules` block is written as any other. It is held by one column for
each part of the key:

```goql
entity Slot {
  row: Int
  column: Int
  label: String
  reservations: Set<Reservation>

  rules {
    primary(row, column)
  }
}

entity Reservation {
  id: Uuid @primary
  slot: Slot      # slot_row, slot_column
  moved: Slot?    # moved_row, moved_column
  day: Date

  rules {
    unique(slot, day)
  }
}
```

- **Columns.** In the order of the key, each of the type of its part, named after the reference and the part by the naming
  convention (the member of the part, not its `@column`). One foreign key covers them all, and the database refuses a row
  whose values are not together in one row of the target.
- **A part that is a reference** gives the columns of that reference, all the way down (`booking_seat_row`). A key that
  leads back to itself is `ORM340`; a part that leads to no key, or a key of more than 32 columns, is `ORM165`.
- **Optional.** `?` makes every column optional, and a `check` keeps them all null or all set.
- **`@column`** names one column, so it cannot be written on such a reference (`ORM341`). A
  `check` and the `where:` of an index cannot name it whole (`ORM342`): they read one part of it, as in
  `check((kind == "Class") == (room.id is not null))`. A part that an optional reference shares has no value there while
  the reference is null, as in a query.
- **C#.** Every entity with a primary key gets a `readonly record struct <Entity>Key(…) : IEntityKey<Entity>` (for
  single-part keys too, e.g. `UserKey(Guid Id)`), and every alternate unconditional `unique` that does not hold the whole
  primary key gets `<Entity>By<Parts>(…)` (e.g. `RoomByTenantIdAndCode(Guid TenantId, string Code)`). When a `by (…)` key
  holds the whole primary key (such as `(tenant_id, id)` on a single-PK `Student`), its C# type is `<Entity>Key`. The
  entity holds `SlotKey Slot` (no `SlotRow`/`SlotColumn` beside it), has no implicit conversion from raw values, and
  carries a generated reflection-free `System.Text.Json.Serialization.JsonConverter<T>` (scalar JSON for 1-part keys,
  object JSON for multi-part keys; respects `PropertyNamingPolicy`, `PropertyNameCaseInsensitive`, and `NumberHandling`).
  `session.GetAsync(new SlotKey(3, 4))` infers `Slot` from the key without boxing. Name collisions with entities,
  records, other key types, or key members report `ORM632` (`ORM343` for composite-PK entity collisions; `ORM028` when
  two parts of a key share one C# name).
- **JSON source generation (`JsonSerializerContext`).** Two Roslyn source generators in the same project cannot see each
  other's generated types: a DTO that holds a generated key inside a `[JsonSerializable]` context in the same project as
  the `.goql` schema fails to build with `CS0246` inside `System.Text.Json`'s generated code (`CreateValueInfo` helps
  only for a key alone, not for a DTO holding it). Keep the `.goql` schema in its own class library project referenced by
  the application project, or put the underlying scalar value (`booking.Student.Id`) on the DTO when both live in the
  same project.

A query compares, reads and writes the reference as a whole; see
[references to a composite key](shapes-joins-and-subqueries.md#references-to-a-composite-key).

**Migrations** take the reference as one member over its columns. A rename of the reference or of a part of the key
renames the columns. Its columns cannot be filled by one value (`= …`): add it optional, fill the columns with `sql`, then
require it. A change of the key of an entity that is referred to is written with `declare`. The columns of a reference that
was kept do not follow a rename of a part: the part takes its name again before `restore`.

Earlier versions refused these references and suggested value members: when you replace those members with the
reference, `migration create` writes a `keep` of the members and the reference as added. A `rename` cannot turn several
members into one.

### References That Share Members Of The Owner

`by (…)` after the type of a reference names the exact key of the target entity that the reference points to (its primary
key or any unconditional `unique` constraint, even on a keyless entity). Inside `by (…)`, every part is a member of the target;
add `shared` when an owner member of the same name holds that part, or `shared with x` when owner member `x` holds it:

```goql
entity Room {
  id: Uuid @primary
  tenant_id: Uuid
  code: String
  name: String

  rules {
    unique(tenant_id, code)
  }
}

entity Student {
  id: Uuid @primary
  tenant_id: Uuid

  rules {
    unique(tenant_id, id)
  }
}

entity Booking {
  id: Uuid @primary
  tenant_id: Uuid
  student: Student by (tenant_id shared, id) @when_deleted(delete)  # FOREIGN KEY (tenant_id, student_id) REFERENCES student (tenant_id, id) ON DELETE CASCADE
  room: Room by (tenant_id shared, code)                             # FOREIGN KEY (tenant_id, room_code) REFERENCES room (tenant_id, code)
}
```

This matters both for referencing alternate unique keys and for row level security: PostgreSQL does not apply RLS when checking
a foreign key, so including `tenant_id` in the referenced key prevents cross-tenant references.

- **What is referred to.** Every part of the target key is listed inside `by (…)` (in any order). It must match the target's
  primary key or an unconditional `unique` constraint (a partial `unique` with `where:` cannot be referenced). Without one,
  `ORM352` suggests the `unique` to add. The foreign key follows the column order of the matched target constraint.
- **Columns.** Non-shared parts become own columns of the reference (`room_code`, `student_id`); shared parts reuse the
  owner member's column (`tenant_id`).
- **The member of the owner.** A shared part must be held by a compatible member of the owner with the same type, which is
  not `Bytes`, `Json`, `JsonText`, `@generated`, or `@concurrency` (`ORM351`). It may come from a trait or an `abstract entity`,
  several references may share it, and it may be a reference to the same entity when the target part is a reference.
  Target key parts themselves must be required (`ORM629`).
- **A target part that is a reference.** When the owner holds a reference part of the target's key in a plain value member
  rather than a reference to the same entity, name the part down to its value with `shared with`
  (`year.id shared with year_id`). Writing `year shared with year_id` is `ORM351`, and a shared dotted part always takes
  `with <member>` (`ORM628`).
- **Every part shared.** A reference may share every part of its key with members that exist on the owner for their own
  reason (such as `room: Room by (code shared with room_code)`, or a child whose primary key is shared:
  `parent_id: Uuid @primary; tenant_id: Uuid; parent: Parent by (tenant_id shared, id shared with parent_id) @when_deleted(delete)`).
  It owns no column of its own (`@column` is `ORM631`) and is written through its shared owner members. Here alone a shared
  member may be optional, in which case the reference must also be optional (`?`, `ORM630`): when any shared part is null,
  there is no relation. If every shared member is required, `?` is refused (`ORM630`).
- **Optional.** The `?` stands on the type, before `by`: `room: Room? by (tenant_id shared, code)` (putting `?` after `by (…)`
  or writing an invalid `by` clause is `ORM628`). When the reference owns columns, only its own columns are optional; with them
  null there is no reference, whatever the shared member holds.
- **Contextual keywords.** `by`, `shared`, and `with` remain free as entity and member names.
- **Removed forms.** `Student(tenant_id: tenant_id)` and `foreign key` are removed (`ORM105`); `tooling/convert-annotations`
  rewrites `Target(a: b)` into `Target by (…)` automatically.
- **Unknown part.** A name that the target does not have is `ORM350`.
- **C#.** `Booking` exposes `StudentKey Student` (since `(tenant_id, id)` holds `Student`'s whole primary key) and
  `RoomByTenantIdAndCode Room`. `booking.Room.Code` compiles on both `Booking` and a shaped query result, while
  `booking.Room.Name` compiles only on the shaped query result. All-shared references also expose their typed key property
  on the entity, assembled from the owner's shared members.
- **Writing.** A key given to such a reference has to have the shared values of the row, or the write fails and writes
  nothing: see [a key of another owner](shapes-joins-and-subqueries.md#a-key-of-another-owner).

Every join, navigation, collection, shape and comparison uses all the pairs. What a query or a mutation does with such a
reference — including `Room by (tenant_id, code)` parameters, `select b { id; room }`, writing by key (`b.room = room`) or
by parts (`b.room.code = code`), and `insert` `with` bindings — is in
[references that share members](shapes-joins-and-subqueries.md#references-that-share-members).

#### Sharing A Whole Reference

When the key of the target has a reference that the owner has too, share the whole of it: `contract shared`, or
`contract shared with deal` where the owner calls its reference `deal`. No column is added for it, and the database
refuses a term of another contract:

```goql
entity Contract {
  id: Uuid @primary
  tenant_id: Uuid

  rules {
    unique(tenant_id, id)
  }
}

entity Term {
  id: Uuid @primary
  tenant_id: Uuid
  contract: Contract by (tenant_id shared, id)

  rules {
    unique(tenant_id, contract, id)
  }
}

entity Bill {
  id: Uuid @primary
  tenant_id: Uuid
  contract: Contract by (tenant_id shared, id)
  term: Term? by (tenant_id shared, contract shared, id)  # FOREIGN KEY (tenant_id, contract_id, term_id) REFERENCES term (tenant_id, contract_id, id)
}
```

`term` may be optional, and `contract` may not (`ORM351`): with a null in `contract_id` the database would take any
`term_id`. There is no `contract.id shared`, and the error says what to write instead.

`contract shared` needs a reference of the owner to the same entity. Where there is none that can be shared, as with no
such reference, or with an optional one while `term` has columns of its own, hold the column in a value member and share
it in both references, naming the part down to its value:

```goql
entity Contract {
  id: Uuid @primary
  tenant_id: Uuid

  rules {
    unique(tenant_id, id)
  }
}

entity Term {
  id: Uuid @primary
  tenant_id: Uuid
  contract: Contract by (tenant_id shared, id)

  rules {
    unique(tenant_id, contract, id)
  }
}

entity Bill {
  id: Uuid @primary
  tenant_id: Uuid
  contract_id: Uuid
  contract: Contract by (tenant_id shared, id shared with contract_id)
  term: Term by (tenant_id shared, contract.id shared with contract_id, id)
}
```

A reference that owns columns takes no optional shared member (`ORM351`). So `contract_id: Uuid?` goes only with
references that share every part.

#### Sharing A Part That Is A Reference

When `Room` keys on a reference `year: Year` and `Mark` holds the year and room ids as plain members (the same dotted form
works when other parts keep own columns, as in `room: Room by (year.id shared with year_id, id)`):

```goql
entity Year {
  id: Uuid @primary
}

entity Room {
  id: Uuid @primary
  year: Year

  rules {
    unique(year, id)
  }
}

entity Mark {
  id: Uuid @primary
  year_id: Uuid
  room_id: Uuid
  room: Room by (year.id shared with year_id, id shared with room_id)  # FOREIGN KEY (year_id, room_id) REFERENCES room (year_id, id)
}
```

#### A Key Names Every Column It Has

A key that names a reference has all its columns, the shared ones too. With
`enrollment: Enrollment by (tenant_id shared, student_id shared, id)`, `unique(tenant_id, enrollment, sheet_date)` is
`UNIQUE (tenant_id, enrollment_id, student_id, sheet_date)`. A table made by hand with a unique constraint over
`(tenant_id, enrollment_id, sheet_date)` does not have that constraint, so write the part alone:

<!-- example:goql
entity Enrollment {
  id: Uuid @primary;
  tenant_id: Uuid;
  student_id: Uuid;

  rules {
    unique(tenant_id, student_id, id);
  }
}
-->
```goql
entity Sheet {
  id: Uuid @primary
  tenant_id: Uuid
  student_id: Uuid
  sheet_date: Date
  enrollment: Enrollment by (tenant_id shared, student_id shared, id)

  rules {
    unique(tenant_id, enrollment.id, sheet_date)
  }
}
```

- `enrollment.id` is the column that the reference holds for the part `id`, and no other. It is written the same in
  `unique`, `primary`, `matched by` (`matched by s.tenant_id, s.enrollment.id, s.sheet_date`) and
  `.goml`. One step only: `a.b.c` and a part that the reference does not have are refused. A part that is a composite
  reference itself has the columns of its own: one that it shares is named by the member that holds it
  (`unique(grade.tenant_id, grade.enrollment)`).
- An [index](types-and-constraints.md#indexes) takes a part too, and so does `unique` with `where:`, which is one:
  `index(enrollment.id, sheet_date desc)`.
- `ORM345` is a warning for a key that brings a shared column it does not name. Name the member too
  (`unique(tenant_id, enrollment, student_id, sheet_date)`), or the part alone. A project that treats every warning as
  an error keeps building with `<WarningsNotAsErrors>ORM345</WarningsNotAsErrors>`.

## Collections

A collection is the other side of a reference: `posts: Set<Post>` of `User` holds the posts whose reference points to that user.
It has no column, and the generated entity has no member for it. A query reads it by naming it in a shape:

<!-- example:goql
entity User {
  id: Uuid @primary;
  email: String;
  posts: Set<Post>;
}

entity Post {
  id: Uuid @primary;
  title: String;
  author: User;
}
-->
```goql
query users_with_posts() {
  from u in User
  select u { email; posts: { id; title } }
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

<!-- example:name invoice_collections -->
```goql
entity Invoice {
  id: Long @primary
  lines: List<InvoiceLine>(order: [group_no desc, position])
  discounts: Map<String, Discount>(key: code)
  notes: Set<Note>
  marks: Bag<Mark>
}

entity InvoiceLine { id: Long @primary; invoice: Invoice; group_no: Int; position: Int; description: String }

entity Discount { id: Long @primary; invoice: Invoice; code: String; amount: Decimal; rules { unique(invoice, code) } }

entity Note { id: Long @primary; invoice: Invoice; text: String }

entity Mark { id: Long @primary; invoice: Invoice; text: String }
```

Nothing of the options is in the database, and no migration changes because of them. They are about reading, save that
[`index`](#list-with-an-index) also says what an `insert` writes. The `unique` that a `key` asks for is an ordinary
constraint. An option that the collection does not take, one written twice, a quoted name, and options on a member that
is no collection do not build (`ORM300`).

`@order_by(…)` and `@key(…)`, which earlier versions wrote on the member, are `ORM105` with the new declaration,
and [`convert-annotations`](types-and-constraints.md#from-the-earlier-syntax) rewrites them.

### Owner

A collection is read through the one reference of its element that points back. Without any it does not build (`ORM038`);
with several, `owner:` says which one (`ORM039`):

```goql
entity User {
  id: Uuid @primary
  written: Set<Post>(owner: writer)
  edited: Set<Post>(owner: editor)
}

entity Post { id: Uuid @primary; title: String; writer: User; editor: User? }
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

<!-- example:goql
entity InvoiceLine {
  id: Long @primary;
  invoice: Invoice;
  priority: Int;
  position: Int;
}
-->
```goql
entity Invoice {
  id: Long @primary
  lines: List<InvoiceLine>(order: [priority desc, position])
}
```

- The key of the element ends the order, so two elements that agree in every member named still come in the same order on every
  read. An element without a primary key cannot be in a `List` (`ORM181`).
- A member is a value member of the element of any type but `Bool`, `Bytes`, `Json` and `JsonText` (`ORM176`). References are
  not members to order by.
- Values order as in a query's [`order by`](queries.md#order): a missing value first when ascending and last when
  descending, texts by the collation of the database.
- A shape does not have to select the members that order: the statement uses them all the same.
- A shape cannot give a collection an order of its own.
- A `List` has `order` or [`index`](#list-with-an-index), one of them (`ORM310`). Without either it is `ORM175`.

The database sorts the elements of each parent. Where the collection is large, an index over the reference and the members of
`order` can serve both the filter and the order; Goodb does not create it.

### List With An Index

`index` names a member of the element that keeps its position. `start` says the first position of an owner; it is 0 when not
written.

<!-- example:name indexed_invoice -->
```goql
entity Invoice {
  id: Long @primary
  lines: List<InvoiceLine>(index: position)
  notes: List<Note>(index: seq, start: 1)
}

entity InvoiceLine { id: Long @primary @generated; invoice: Invoice; position: Int; description: String }

entity Note { id: Long @primary @generated; invoice: Invoice; seq: Short; text: String }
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

<!-- example:uses indexed_invoice -->
```goql
mutation add_line(invoice: Long, description: String) {
  insert InvoiceLine l { l.invoice.id = invoice; l.description = description }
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

<!-- example:uses indexed_invoice -->
```goql
mutation open_room(invoice: Long, at: Int) {
  update InvoiceLine l
  where l.invoice.id == invoice && l.position >= at
  set { l.position = l.position + 1 }
}
```

A position does not have to be unique, and Goodb neither asks for a `@unique` nor creates one. Where you declare
`unique(invoice, position)`, the statement above can fail on both databases, which check the constraint row by row.

**Two inserts at once may take the same position** on PostgreSQL: at the default isolation level neither sees the row of the
other. Both rows are kept, and the primary key decides which comes first. Where that matters, update the owner first, in the
same transaction, so that the second insert waits for the first:

<!-- example:goql
entity Invoice {
  id: Long @primary;
  changed_at: DateTime?;
}
-->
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

With a `unique(invoice, position)` the second insert fails instead. SQLite runs one writer at a time, so this does not
arise.

**One member, one list.** An insert has to know which value to write, so `ORM313` refuses a list with `index` whose element
has no single reference to the owner (say which with [`owner`](#owner)), and two lists that fill one member of an element
through two references or with two starts.

**Limits.** Past the largest value of the type, PostgreSQL refuses the insert. SQLite holds no column to a range: a `Short` or
an `Int` is stored and fails when it is read, as with other computed values. There is no access by position, such as
`lines[2]`.

### Map

A `Map<K, V>` is looked up by the member that `key` names, and is an `IReadOnlyDictionary<K, …>` in the result:

<!-- example:uses invoice_collections -->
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
- One owner cannot have two elements under one key, so a primary key or a unique constraint of the element has to be
  made of the member, the reference to the owner, or both (`ORM179`, which shows the `unique` to write). It is the
  columns that count: one that a composite reference shares is a column of that reference.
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
  id: Long @primary
  tags: Set<String>
  images: List<String> @column("image_urls")
  titles: Map<String, String>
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
  id: Long @primary
  emails: Set<String>(from: Contact, value: address)
  history: List<String>(from: Contact, value: address, order: [position])
  titles: Map<String, String>(from: ProductTitle, key: locale, value: text)
}

entity Contact { id: Long @primary; product: Product; address: String; position: Int }

entity ProductTitle { id: Long @primary; product: Product; locale: String; text: String; rules { unique(product, locale) } }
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

<!-- example:name customer_tables -->
```goql
record Address {
  street: String @max_length(40)
  number: Int
  zip: String? @column("zip_code")
}

entity Customer {
  id: Long @primary
  titles: Map<String, String>(table: "customer_titles", owner: "cust_ref", key: "locale", value: "text")
  addresses: List<Address>(table: "customer_addresses", index: "seq")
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
[parameter](mutations.md#records-as-parameters).

As an item of a collection with `table:`, a record holds values only and at most 63 of them, and is not for a `Set`
(`ORM414`). `@column` and the constraints apply there, where it is stored. A `JsonText` member is kept as it is written and
never compared, so an item that has one is not removed with `-=` nor sought with `Contains`.

**Reading.** Like a collection of entities, it is not a member of the entity class: a shape takes it, as
`select c { id; titles; addresses }`, and it comes in the same round trip. A `List` comes in the order of its positions. A
`List` or `Map` of a `record` takes a shape of its members too, `addresses: { street; zip }`.
[Writing and searching](advanced-units.md#collections-with-a-table-of-their-own) are as for a column.

**The columns that the table has for itself.** An item of a `record` is read with its members and with two or three names
that the table adds, which a query uses wherever it can name a member of the item (`any`, `all`, `count`, and a shape of the items):

| Name | What it is | In |
| --- | --- | --- |
| `position` | the position in a `List`, whatever `index:` calls its column | `List` |
| `key` | the key, whatever `key:` calls its column | `Map` |
| the owner entity, in lower camel case (`customer`) | the reference back to the owner, with `.id` or the members of its key | all |

<!-- example:uses customer_tables -->
```goql
query customers_first_street(street: String) {
  from c in Customer
  where any(from x in c.addresses where x.position == 0 && x.street == street)
  select c { id; addresses: { street; position; customer: { id } } }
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

**Under a policy.** When the owner has a [policy](schema-basics.md#session-values-and-policies), each of its collection tables has one of its
own, `<table>_policy`, which reaches a row only where the row of its owner is, for reads and writes. So SQL of your own
cannot reach the items of an owner that the session does not see. Migrations write it with the policy of the owner. A
role that the policies hold needs `GRANT`s on these tables as on that of the owner. On SQLite, which does not isolate, a
`policy` of the owner refuses these tables as it does that of the owner.

An entity with a policy for one command (`for:`) takes no collection with `table:` (`ORM552`): a role that may only read the
owners could write their items. Keep the collection in a column (without `table:`), declare the items as an entity with
policies of its own, or remove `for:` (which gives that role every command).
