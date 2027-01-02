# Shapes, Joins, And Subqueries

Loading related entities with shapes, projecting into your own C# types with `into`, working with references and composite keys, joins, `let`, subqueries, aggregates, rowless queries, and row locks.

## Shape Query

A shape selects an object with its relationships, in one round trip. Braces after a reference or a collection choose its members:

<!-- example:define article goql
entity Person {
  id: Uuid @primary;
  name: String;
}

entity Article {
  id: Uuid @primary;
  title: String;
  writer: Person;
  tags: Bag<Tag>;
}

entity Tag {
  id: Uuid @primary;
  article: Article;
  label: String;
  owner: Person;
}
-->

<!-- example:uses article -->
```goql
query article_with_tags(id: Uuid) {
  from a in Article
  where a.id == id
  select one a {
    title
    writer: { name }
    tags: { id; label; owner: { name } }
  }
}
```

The result is a tree of immutable records: `Writer` is a nested record, nullable when the reference is optional, and `Tags` is a
collection of the [kind it was declared with](references-and-collections.md#collections), empty when there are no elements. A shape of a `Set`
has to select the key of its elements. Every value reads exactly as it does through the entity.

A query without `stream` holds the whole list in memory, collections included. A
[`stream query`](queries.md#lists-and-explicit-streams-stream-query) holds one row at a time, with its collections whole.

- The elements of a `List` come in its `order`; those of the other collections in no particular order.
- A shape is nested at most 32 deep, a member path such as `a.writer.name` has at most 32 members after the alias, and
  the type name after `into` has at most 32 parts after the first (`ORM001`).
- An element can select references at any depth, but not another collection (`ORM037`).
- The collection's entity needs one reference back to the owner, such as `Tag.article`: without any (`ORM038`) or with several
  (`ORM039`), its elements cannot be told unless the collection says so with
  [`owner:`](references-and-collections.md#owner).

A composition such as `select { title = a.title; editor = a.editor.name }` reads through references too. When `editor` is optional, the
member is null for a row without one, so a record named in `into` has to declare it as nullable.

### One Member Instead Of An Object

A collection can give one member of its elements, without a record around it. Where `Article` has `tags: Bag<Tag>`:

<!-- example:uses article -->
```goql
query article_labels(id: Uuid) {
  from a in Article
  where a.id == id
  select one a { id; tags: label }
}
```

The name before the colon is the collection, and the one after it the member. Over a `List` or a `Bag`, `Tags` is an
`IReadOnlyList` of the values, and over a `Map` an `IReadOnlyDictionary` from the key to the value. The member is a value member, or the id of a single reference (`owner.id`); an optional one gives optional values. An
object, a collection or a longer path is `ORM304`. A `Set` takes only the member that is its whole key, such as `tags: id`,
which gives an `IReadOnlySet` of the ids.

## Into A Type Of Your Own

A composition may build a type you declare, such as a record of your application layer:

<!-- example:uses article -->
<!-- example:csharp
namespace MyApp;

public sealed record ArticleFeedDto(string AuthorName, string Headline);
-->
```goql
query article_feed(id: Uuid) {
  from a in Article
  where a.id == id
  select one { headline = a.title; authorName = a.writer.name } into MyApp.ArticleFeedDto
}
```

```csharp
public sealed record ArticleFeedDto(string AuthorName, string Headline);
```

The members are matched to the constructor parameters **by name**, not by position: the generated code is
`new ArticleFeedDto(Headline: ..., AuthorName: ...)`. The name of a parameter is the member's name in PascalCase (`last_name`
fills `LastName`), so a class whose constructor parameters are camelCase does not match. A member whose name the constructor
does not have (`CS1739`), a required parameter that no member fills (`CS7036`) and a wrong type (`CS1503`) are C# build errors
on the generated call.

### A Shape And Its Objects

The root of a shape, and each nested object, to-one or to-many, may name the type that it builds, after its `}`:

<!-- example:goql
entity Customer {
  id: Uuid @primary;
  name: String;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  items: Set<OrderItem>;
}

entity OrderItem {
  id: Uuid @primary;
  order: Order;
  quantity: Int;
}
-->
<!-- example:csharp
using System;
using System.Collections.Generic;

namespace Domain;

public sealed record Customer(Guid Id, string Name);
public sealed record OrderItem(Guid Id, int Quantity);
public sealed record Order(Guid Id, Customer Customer, IReadOnlySet<OrderItem> Items);
-->
```goql
query order(id: Uuid) {
  from o in Order
  where o.id == id
  select one o {
    id
    customer: { id; name } into Domain.Customer
    items: { id; quantity } into Domain.OrderItem
  } into Domain.Order
}
```

```csharp
public sealed record Customer(Guid Id, string Name);

public sealed record OrderItem(Guid Id, int Quantity);

public sealed record Order(Guid Id, Customer Customer, IReadOnlySet<OrderItem> Items);
```

- Each `into` stands alone. A nested object without it keeps its generated record, and an `into` on a nested object asks none
  of the root, nor the reverse. The record of the root or of a node names the type of the user by that type.
- The constructor is called with named arguments, as after a composition, and the types need no interface and no reference to
  Goodb. The SQL is that of the shape without `into`.
- Your type may have a member that no generated record can, as `clone` or `equals`; only a repeated name is an error.
- An optional reference without a row gives `null`, so the parameter it fills has to take it.
- A collection keeps the kind it was declared with: `IReadOnlySet`, `IReadOnlyList` or `IReadOnlyDictionary` of your type.
- **A `Set` compares your type by the key of its elements**, which the shape has to select: by the properties named as the
  members of the key (`Id`; for a key that holds a reference, `Owner.Id`), not by the `Equals` of the type. A type without
  such a property is a C# error (`CS0117`). Classes, records and structs work.

A query in parentheses names the type of its rows in the same way, after its shape or its composition:

<!-- example:goql
entity Customer {
  id: Uuid @primary;
  orders: Set<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  day: Date;
  total: Decimal;
}
-->
<!-- example:csharp
using System;

namespace Domain;

public sealed record OrderSummary(Guid Id, decimal Total);
-->
<!-- example:wrap
query recent_orders() {
  from c in Customer
  /* block */
}
-->
```goql
select {
  recent = (from o in c.orders order by o.day descending take 3 select o { id; total } into Domain.OrderSummary)
}
```

A query of a group takes `into` as any other. `returning` takes no shape and no `into`.

`into` follows a shape or a composition. After a `select` of an entity, of members (`{ a.id; a.title }`) or of a value it is
`ORM059`; after one member of a collection (`tags: label into T`), whose elements are values, `ORM400`; and in a query in
parentheses whose rows are no member of the result, such as the source of a `count`, `ORM401`.

A member called `into` that follows a nested shape on the same line needs `;`: `writer: { name }; into`.

## The Key Of A Reference

The row that refers holds the key of its target, so reading members of that key alone joins nothing:

<!-- example:define badge goql
entity User {
  id: Long @primary;
}

entity Badge {
  id: Long @primary;
  owner: User;
}
-->

<!-- example:uses badge -->
```goql
query badges_of(owner: Long) {
  from b in Badge
  where b.owner.id == owner
  order by b.owner.id
  select b { id; owner: { id } }
}
```

This is so in `where`, `order by`, `select`, shapes, `let`, aggregates, and the `where` of an `update` or a `delete`, for
a key of one member or of several. An optional reference that is not there reads as `null`, as through a join.

The target is joined when something else is read from it: another member, a collection, or a shape that names either. The
join is of the whole row, so a shape such as `owner: { id; name }` reads its `id` from the joined row too.

One value is read through the join all the same: where a part of the key is itself a reference that shares a column with
another part, the member that it shares (`p.slot.shelf.buffet.id`, for which `p.slot.buffet.id` joins nothing).

What is read from the row is what the row holds, whether or not its target can be read. Where a join would leave a row out,
reading the key alone keeps it:

- in a database that has no foreign key for the reference ([baseline](existing-databases.md#migrations-the-baseline)), a row
  that points at no row;
- a row that points at one that a [policy](multi-tenancy.md) of the target hides. The policy of the entity of the row
  holds as ever, but the policy of the target does not filter the rows that refer to it. To keep only rows whose target the
  session can read, read a member of it that is not of its key, or say the condition on the entity that refers.

## References To A Composite Key

A [reference to an entity with a composite key](references-and-collections.md#references-to-a-composite-key) is used as any other. Each
form works on every column of it:

<!-- example:goql
entity Slot {
  row: Int;
  column: Int;
  label: String;

  rules {
    primary(row, column);
  }
}

entity Reservation {
  id: Uuid @primary;
  slot: Slot;
}
-->
```goql
query by_slot(slot: Slot) {
  from r in Reservation
  where r.slot == slot
  order by r.slot
  select { id = r.id; row = r.slot.row; label = r.slot.label }
}
```

| Form | What it does |
| --- | --- |
| `r.slot = slot` | writes every column; a parameter or a `with` binding that holds a key of `Slot` |
| `==`, `!=` | equal when every column is, different when any is |
| `is null`, `is not null` | as for any optional member |
| `r.slot.row` | read from the row itself, without a join |
| `r.slot.label` | one join, on every column |
| shapes, `join`, `let`, `order by` (in the order of the key), `matched by`, collections | every column |

**A parameter** whose type is an entity holds a key of it: `student: Student` is `StudentKey` in C#, `slot: Slot` is
`SlotKey`, and `room: Room by (tenant_id, code)` is `RoomByTenantIdAndCode` (`?` and `= null` work as for a value; `shared` is
refused on parameter and `record` keys with `ORM633`, as is `by (…)` on a non-entity or non-matching key). A name that
several other modules declare takes its module, `venue: hall.Venue` (`ORM043`). A list of entities is refused (`ORM555`):
a `List` parameter holds only value types and scalars, or [records](mutations.md#an-insert-from-a-list) in a mutation
(records may themselves declare single-PK, composite-PK, and `by (…)` entity key members). Anywhere a single scalar value
is expected, such as `<` or `+`, a reference is `ORM342`: name one of its parts.

## A Reference Compared With Its Key

A reference holds a typed key, and `==` / `!=` compares keys of the same type (`b.owner == owner`, `b.room == room`),
reading the row's columns without a join. Comparing a reference directly with a plain scalar value is `ORM634` (name the
part `b.owner.id == owner_id`, or declare the parameter as the entity key `owner: User`); comparing incompatible key types
(such as `RoomKey` vs `RoomByTenantIdAndCode`) is `ORM635`.

<!-- example:uses badge -->
```goql
query badges_of(owner: User) { from b in Badge where b.owner == owner select b }
```

Selecting a reference in a shape (`select b { id; owner }`) or composition (`select { b.id; b.owner }`) projects the typed
key (`UserKey`, `RoomByTenantIdAndCode`, nullable when optional). Reading a held part (`b.room.code`) reads the row with
no join; reading another member (`b.room.name`) joins `Room` over every pair of the key. Backlink collections
(`bookings: Set<Booking>` on `Room`) likewise correlate over every pair of the reference's key.

## References That Share Members

A [reference that shares members of its owner](references-and-collections.md#references-that-share-members-of-the-owner) is read,
compared and followed with every pair of columns. It can be written either as a whole key (`e.student = student`, which
writes the reference's own columns and checks shared parts) or by its own parts (`e.student.id = student_id`):

<!-- example:goql
entity Student {
  id: Uuid @primary;
  tenant_id: Uuid;

  rules {
    unique(tenant_id, id);
  }
}

entity Enrollment {
  id: Uuid @primary;
  tenant_id: Uuid;
  student: Student by (tenant_id shared, id);
}
-->
```goql
mutation move(id: Uuid, tenant: Uuid, student: Student) {
  update Enrollment e where e.id == id && e.tenant_id == tenant set { e.student = student }
}
```

- **Writing by key:** `e.student = student` writes `student_id` alone (assigning a plain value or a mismatched key type is
  `ORM635`). The shared member is assigned by its own member (`e.tenant_id = …`), and an `insert` that leaves it out is
  the same error as for any required member. When the target key carries a shared part (e.g. `RoomByTenantIdAndCode`),
  **its shared parts have to match those of the row**, or the call throws [`SharedPartMismatchException`](#a-key-of-another-owner).
  The same holds for copying another reference (`e.mentor = e.other`) and for the `update` of a conflict. An optional
  reference set to `null` is not compared.
- **Writing by parts:** `b.room.code = code` writes the reference's own column(s) directly from plain values. Every own
  part must be assigned; assigning a shared part (`b.room.tenant_id = …`), omitting an own part, mixing whole and part
  assignment, or assigning directly to an all-shared reference (`b.room = …`) is `ORM636`. So is a `null` beside a value in
  the parts of one optional reference (`b.seat.row = null; b.seat.col = 1`), which is there whole or not at all: write
  `b.seat = null`. Of a parameter that may be missing only the database knows, and its `CHECK` refuses the half.
- **`with` bindings:** a `with` binding of an `insert` without `returning` holds the entity's primary key (`<Entity>Key`).
  Assigning that binding to a reference that points by another key (`by (code)`) is `ORM637`: take the referenced part
  from the `insert` (`returning r.code`) and assign by parts (`b.room.code = code`).
- `r.a == r.b` between two references of the same key type compares every pair.
- A `Set` of them in a shape selects every member of the key of the element, the shared one included.

### A Key Of Another Owner

```csharp
try
{
    await session.Move(id, tenant, student); // student.TenantId has to be the tenant of the enrollment
}
catch (SharedPartMismatchException mismatch)
{
    // mismatch.Entity "school.Enrollment", mismatch.Reference "student", mismatch.Member "tenant_id"
    // mismatch.Position is the 0-based index in an insert from a list, or null otherwise
}
```

No row is written, also by an `update` that reaches several rows of which one differs. The exception names no value, and
is not how "no row was found" looks: that stays a count of 0 or a null result. For an item of an `insert` from a list,
`Position` gives the zero-based index of the item and the message also names the index and the list parameter; without a
list, or when the database found the mismatch, `Position` is `null`.

- When the statement gives both values, they are compared before anything is sent, so a transaction of yours stays able
  to commit. A date and time is compared to the microsecond, as it is stored. Parameters, members of a
  `record` (for a list, those of each item), literals, session values and the key of a `with` binding are values it gives, and the statement gives the shared member by one of:
  - assigning it (`e.tenant_id = tenant`);
  - in the `where` of an `update`, comparing it with `==`, alone or joined by `&&`
    (`where e.tenant_id == tenant && e.id == id`, or by the key of a reference, `e.holder.id == holder`);
  - for `else update`, writing it in the insert where `matched by` holds it
    (`matched by e.tenant_id, e.id`).
- As in an `insert`, the comparison comes first, whatever rows are there. An `update` that would reach no row throws
  instead of answering 0 or null. An upsert whose `update` of the conflict is given a key of another owner throws too when
  there is no conflict, although its insert alone would have been accepted: nothing is inserted.
- Where only the database knows the value, the statement compares it, without another round trip: the `where` does not
  fix it (`||`, `!=`, a range, a calculation, a value of another type), the value is a `with` binding that may be null, or
  it is, or is compared through, a `String` in a column of another [type](custom-types-and-database-features.md#column-types), which may
  compare otherwise than C#. It
  fails as any statement does: **the transaction is over**, and
  [cannot be committed](sessions-and-transactions.md#after-an-error). PostgreSQL logs the failure as an invalid boolean
  (`22P02`), with a text that names the member.
- After a `with` binding has run, a mismatch undoes the block [`atomic`](sessions-and-transactions.md#all-or-nothing-atomic)
  that holds the two commands. Without a block, what the binding wrote stays; in a transaction of the session, the
  transaction can no longer be committed.

## Joins

<!-- example:goql
entity Order {
  id: Uuid @primary;
  code: String;
}

entity Product {
  id: Uuid @primary;
  code: String;
  price: Decimal;
}
-->
```goql
query priced_orders() {
  from o in Order
  left join p in Product on o.code == p.code
  order by o.id
  select { id = o.id; price = p?.price }
}
```

The `on` condition compares a member of the joined row with names read before it. The alias of a `left join` may have no row, so its
members are read with `?.` (`ORM141`), and `?.` is written nowhere else (`ORM142`). `where p is null` keeps the rows without a
match. Its collections are written the same way, as in `(from l in p?.lines select l.id)`, and are empty where there is no row. Select the members of a joined row; the row as a whole is not selected.

A `join` follows a reference or a collection of a row before it, and needs no `on`: the reference already says how the two are joined.

<!-- example:goql
entity Owner {
  id: Int @primary;
  name: String;
}

entity Job {
  id: Int @primary;
  title: String;
  owner: Owner;
  backup: Owner?;
  steps: Bag<Step>;
}

entity Step {
  id: Int @primary;
  job: Job;
  minutes: Int;
}
-->
```goql
query jobs_of(name: String) {
  from j in Job
  join o in j.owner
  where o.name == name
  order by j.id
  select { j.title; owner = o.name }
}

query long_steps() {
  from j in Job
  left join s in j.steps on s.minutes > 60
  order by j.id
  select { j.title; minutes = s?.minutes }
}
```

```sql
FROM "job" "j" INNER JOIN "owner" "o" ON "j"."owner_id" = "o"."id"
FROM "job" "j" LEFT JOIN "step" "s" ON "s"."job_id" = "j"."id" AND "s"."minutes" > $1
```

- The path begins at a row that is read before it, and may go through references, as in `join c in j.owner.company`. It is written with `.`, also after
  the alias of a `left join`. A key of several members is joined whole.
- `join` leaves out the rows that have no such row, as where an optional reference is empty. `left join` keeps them.
- `on` is for what the relation does not say. An `on` that says it again is an error, which shows the path to write (`ORM711`).
- After `join o in j.owner`, `j.owner` is the row of `o`, and the table is joined once: `j.owner.name` and `select j { owner: { name } }` read it too. After a `left join`
  with an `on`, or of a reference that is not optional, the two may differ, and the table is joined twice.
- After `join b in j.backup`, `j.backup.company` and `b.company` are two joins and not the same: where the company is missing or a policy hides it, the first is null and keeps
  the row, and the second takes the row away.
- A collection of values, one with `table:`, and a collection named by a `let` are not followed (`ORM140`).

Not supported yet, and reported as such (`ORM140`): grouping, windows, traversal, a second `from`, a list parameter or a collection
as the source of the outer query. A mutation reads no collection (`ORM140`, or `ORM065` for one named alone); `let` and `join` are syntax errors there (`ORM001`),
as is every form of this section in a `check`.

## Let

A `let` after `from` is one value for each row. A `let` before `from` is one value for the whole query.

<!-- example:define customer_orders goql
entity Customer {
  id: Uuid @primary;
  name: String;
  limit: Decimal;
  orders: Set<Order>;
}

entity Order {
  id: Uuid @primary;
  customer: Customer;
  day: Date;
  total: Decimal;
  code: String;
  status: String;
  open: Bool;
}
-->

<!-- example:uses customer_orders -->
```goql
query spent_within_limit() {
  from c in Customer
  let spent = sum(from o in c.orders select o.total)
  where spent <= c.limit
  order by spent descending, c.id
  select { name = c.name; left = c.limit - spent }
}
```

<!-- example:uses customer_orders -->
```goql
query share_of_the_day(day: Date) {
  let total = sum(from o in Order where o.day == day select o.total)
  from o in Order
  where o.day == day
  order by o.id
  select { o.id; share = o.total / total }
}
```

### Before `from`

The value is a parameter, a value of the session, a literal, a call, an aggregate over a query of its own, an earlier `let`,
or an expression of these. It reads no row of the `from` below it. Every clause and every query inside can read it, but
`skip` and `take`, which need a parameter or a number. The rows of a query are not one value: write
`max(from o in Order select o.day)`.

- A function of the database is called at most once, and not at all when nothing reads the value. With
  `let t = unaccent(text)` and a declared `function unaccent`, `where o.name == t` can search the index of `name`.
- A value that is computed from one that reads rows or calls a function is computed once too, and an index serves a condition with it,
  also [under a policy](queries.md#the-instant-of-a-date-and-a-time). It is written where it is read in a view, in parentheses under a
  `when`, and on SQLite where it reads `now()`. So is, everywhere, one that is computed from parameters alone: an index serves it too, but
  for one with `??` under a policy where `plan_cache_mode` forces generic plans.
- Of no rows, `count` and `sum` are 0. `average`, `min` and `max` are missing, so a comparison with one keeps no row.
- **In parentheses**, as in `(let n = new_id() from o in c.orders select { o.id; n })`, it is one value for each row around
  the parentheses, whether the query reads that row or not. So it is in `count(let n = … from …)`.
- There is no place to compute a call once for each row around in a mutation, after a `group`, in the `on` of a `join`, in
  a clause with `when`, or on a side of `? :`, `??`, `&&` or `||` that is not always computed. A [`@pure`](custom-types-and-database-features.md#a-pure-function)
  function is called there where its value is read. Another one is `ORM703`: name the value with a `let` after the `from`
  around, or pass it as a parameter.

`let` of a query in parentheses names its rows. They are read where the name is used, with the SQL that the query would
have there, also when every function of the database that it calls is [`@pure`](custom-types-and-database-features.md#a-pure-function).

A query that calls another function and is read more than once has its rows once, so a `tag = new_id()` of it is the same in
every place. This has a cost: a filter outside of the named query reads all its rows, with no index. Write the filter inside
the parentheses, or `@pure` before the function if it gives the same for the same arguments.

- In a loop, as after the outer `from`, it has its rows once for each row around it, whether it reads that row or not. Every
  row of the query is kept in one value of the row around, so a long query costs memory for each.
- It is `ORM703` where a call has no place in the loop, and where the query selects a `Bytes`. Name it before the main
  `from`, or read it once.
- It selects values, or the whole row of an entity. One that selects a reference, as `o.customer`, is `ORM703` when it is
  read more than once. Select each value as a member, or read it once.

On SQLite, a `now()` inside of a named query or an aggregate that is computed once may be some milliseconds later than
another `now()` of the statement. `let at = now()` is the same everywhere.

### After `from`

A value that is read once is written where it is read. One that is read twice or more is computed once for each row:
`let id = new_id()` is another one in each row, and the same wherever the row reads it. A read in an aggregate, in a query in
parentheses, or in the `order by` before a `skip`, `take` or `pick` counts as two, and so does an argument that the body of
a function reads twice.

- It is computed before any `? :`, `??`, `&&` or `||` that reads it is judged. So a call that can fail, as the square root
  of a number that may be negative, belongs inside the branch and not in the `let`.
- A call that names no row, as `unaccent(text)`, is made again for each row, and no index serves a condition with it. Write
  that `let` before `from`.
- After a `group` with no `skip`, `take` or `pick` between it and the `let`, it is written where it is read, so `new_id()`
  would be another one at each place.
- In a query in parentheses, one that is read twice or more, calls a function without `@pure` and names no row is another
  one for each of its rows and for each row of the queries around it: ten customers with five rows each have fifty. One that
  reads a group around it by `count(g)` or `any(g)` alone counts as one that names no row.
- One that names a row, or another `let` that is computed once, is not tied to the other rows. So a function that gives a new
  value each time may give the same one for several outer rows. The same holds for a `let` that is read once, for one that
  follows a `group` in the parentheses with no `skip`, `take` or `pick` between them, and for a call with no `let`.

## Queries In Parentheses

A query in parentheses reads a collection of a row (`c.orders`) or an entity (`Order`). It can be a member of the result, with its
own `where`, `order by`, `skip`, `take` and `distinct`, read in the same round trip:

<!-- example:uses customer_orders -->
```goql
query recent_orders() {
  from c in Customer
  order by c.id
  select {
    name = c.name
    recent = (from o in c.orders order by o.day descending take 3 select { o.id; o.day })
    codes = (from o in c.orders order by o.code select distinct o.code)
  }
}
```

It may use the names of the query around it; the reverse is not possible. It selects members (`{ o.id }` or `{ n = value }`), a shape
(`o { id }`) or one value (`o.code`), and takes no `when`. With [`select one`](queries.md#one-row-at-most-select-one)
it gives an object or a value that may be missing, in place of a list. A collection inside a collection is not supported (`ORM037`).

A `List` is read in its order. An `order by` of the query goes first and the order of the list breaks its ties, so a `take` picks
the same rows every time; `distinct` results are ordered only by what they select. A query in parentheses over a `Map` gives a
list in no stated order: only a shape gives a dictionary.

Queries in parentheses and aggregates nest at most 8 deep, a `let` is made of another at most 32 deep, and clauses follow a page
or a `pick` at most 32 times.

## One List From Several Queries

`also` puts the rows of one query after those of another, and the clauses that follow apply to all of them:

<!-- example:define payments goql
entity Account { id: Uuid @primary; }
entity Payment { id: Uuid @primary; account: Account; day: Date; amount: Decimal; }
entity Refund { id: Uuid @primary; account: Account; day: Date; amount: Decimal; reason: String?; }
-->
<!-- example:uses payments -->
```goql
query statement(account: Uuid) {
  from e in (
    from p in Payment
    where p.account.id == account
    select { p.day; p.amount; kind = "payment"; reason = null }
  ) also (
    from r in Refund
    where r.account.id == account
    select { r.day; r.amount; kind = "refund"; r.reason }
  )
  order by e.day descending
  take 20
  select e
}
```

It is one statement (`UNION ALL`), and the page is of the whole list. The parentheses are always written, also around a
single query: `from e in (from p in Payment select { p.id })`. Inside them, every clause is of that query alone, `order
by` and `take` included.

With `order by` and `take` after `also`, PostgreSQL may have to read and sort every row that the filters of the queries
leave, where a page of one query can stop at its last row from an index. For a page over a large table, measure it with
`EXPLAIN (ANALYZE)`. Where it sorts them all, give each query the same `order by` and a `take` of its own, and keep those
after `also`: each query can then stop early, and only their rows are put in order. For 20 of 20,500 rows that took 0.2 ms in place
of 9 ms. Each takes as many rows as the page, together with those that `skip` passes over, so give it `skip + take` as a parameter
of its own:

<!-- example:uses payments -->
```goql
query statement_from(account: Uuid, passed: Int, size: Int, reach: Int) {
  from e in (
    from p in Payment
    where p.account.id == account
    order by p.day descending, p.id
    take reach
    select { p.id; p.day; p.amount; kind = "payment" }
  ) also (
    from r in Refund
    where r.account.id == account
    order by r.day descending, r.id
    take reach
    select { r.id; r.day; r.amount; kind = "refund" }
  )
  order by e.day descending, e.id, e.kind
  skip passed
  take size
  select e
}
```

Here `reach` is `passed + size`. It is the same page only where **no two rows have one place in the order**: here the key tells two
payments of one day apart, and `kind` a payment from a refund. With `order by e.day` alone PostgreSQL may give other rows of
the same day than the longer form does. Nor is it the same where a clause after `also` removes, repeats or groups rows, as `where`, `join`,
`distinct` or `group` do. Where the lists need not be one, write two queries.

- **Equal rows stay.** `select distinct e` removes them.
- **Members are matched by name**, never by position. Every query selects the same ones. What one of them lacks is
  written as `reason = null` there, and is optional in the list. A member that is optional in one query is optional in the
  list (`ORM686`).
- **The types are one type**, or numbers of which one converts to the other: an `Int` and a `Decimal` are a `Decimal`.
- **Each query selects values with a name**: no whole row, no collection of an entity, and of a reference a part of its
  key, `account = p.account.id` (`ORM687`).

`select e` gives a record with every member, in the order of the first query. `select { … }`, `join`, `let`, `where`,
`group`, `into` and `stream query` work as over an entity, and so does a query inside another one:
`count(from e in (…) also (…))`. Policies, session values and `when` hold inside each query, also
where a name of it is read. A source joins at most 64 queries, and those of one unit are at most 256. The rows are of no table, so
they are not locked (`ORM491`).

A `let` before `from` can give each query a name, and the SQL is the same:

<!-- example:uses payments -->
```goql
query statement_page(account: Uuid) {
  let payments = (
    from p in Payment
    where p.account.id == account
    select { p.day; p.amount }
  )
  let refunds = (
    from r in Refund
    where r.account.id == account
    select { r.day; r.amount }
  )
  from e in payments also refunds
  order by e.day descending
  select e
}
```

`also` stays free as a name.

## Aggregates

`any`, `all`, `count`, `sum`, `average`, `min`, and `max` are built-in functions that take a collection (`count(c.orders)`), a `let`
of one (`count(matching)`), or a query directly without inner parentheses (`sum(from o in c.orders select o.total)`), in any
clause. `count` and `any` do not need `select` when counting or testing rows (write `select distinct` to count distinct values:
`count(from o in c.orders select distinct o.code)`; before a parenthesis it is the same word, `select distinct (o.code ?? "")`,
unless the schema declares a `function distinct`, which `distinct(…)` then calls). `all` takes a query that selects a `Bool`; `sum`, `average`, `min`, and
`max` take a query that selects one value (or a `let` / entity-backed value collection of one). A filter through them never
repeats the rows of the outer query.

| Function | Type | Of no rows |
|---|---|---|
| `any`, `all` | `Bool` | false, true |
| `count` | `Int` | 0 |
| `sum` | `Int` for `Byte`, `Short` and `Int`; otherwise the type of the values | 0 |
| `average` | `Double` for whole numbers; otherwise the type of the values | null |
| `min`, `max` | the type of the values: numbers, texts, dates and times | null |

A `Decimal` sum, minimum and maximum are exact on both databases, and an average is rounded to 12 places, half away from zero. A sum
that does not fit its type fails. On a column-stored collection of values, only `count(p.tags)` is supported (`ORM613`).
The seven aggregate names are not reserved (members, aliases, parameters, and `let` bindings may still use them), but a
schema `function` cannot have one of these names (`ORM614`). Invalid arguments, incompatible value types, and aggregates in
disallowed places (`@check`, policies, `index(…, where:)`, `@default`, mutations) are `ORM610`–`ORM612`. A mutation takes
`any(from …)` and `all(from …)` in the `where` of an `update` and of a `delete`, and each aggregate over a query in the `set` of an
`update`; see [mutations](mutations.md#rows-with-others-and-without).

### One Member Of Each Item

`sum`, `average`, `min`, and `max` of one member have a short form, `<collection>.each.<member>`. It is the long form written
with fewer words: the SQL, the type, and what it gives for no rows and for null are the same.

| Short form | Long form |
|---|---|
| `sum(c.orders.each.total)` | `sum(from o in c.orders select o.total)` |
| `max(p.reviews.each.score)` | `max(from r in p.reviews select r.score)` |
| `sum(g.each.total)`, after `group … into g` | `sum(from o in g select o.total)` |

Use the short form to read one member of every item. Write the long form for everything else: a condition (`where`), a
calculation for each item (`o.price * o.quantity`), a path (`o.product.price`), a method, or `distinct`. A calculation over the
result needs no long form: `sum(c.orders.each.total) * 2`.

- The collection is one of a row (`c.orders`, also of records in a table of its own), a `let` that names one, or a group; not
  an entity (`ORM641`).
- Exactly one member follows `each` (`ORM642`); `each` alone never means all of them (`ORM643`).
- It stands only in those four functions (`ORM640`): `count(c.orders)` and `any(c.orders)` are short already.
- `each` stays free as the name of a member, an alias, a `let`, a parameter, or a unit. Only a key of a group cannot have it
  (`ORM644`), because `g.` gives the keys too.

## Grouping

`group <rows> by <key>, … into <name>` groups rows by one or more keys and binds the grouped rows to `<name>`. It compiles
into a single SQL statement using `GROUP BY`, `HAVING`, `FILTER (WHERE …)`, and `COUNT(DISTINCT …) FILTER (WHERE …)` on both
PostgreSQL and SQLite.

<!-- example:goql
entity Shop {
  id: Int @primary
  name: String
}

entity Customer {
  id: Int @primary
  name: String
}

entity Currency {
  code: String @primary
  rate: Decimal
}

entity Order {
  id: Int @primary
  shop: Shop
  customer: Customer
  currency: Currency
  status: String
  total: Decimal
  day: Date
}

entity Delivery {
  id: Int @primary
  order: Order
  carrier: String?
}
-->
```goql
query sales_by_shop(since: Date) {
  from o in Order
  where o.day >= since
  group o by shop = o.shop into g
  let revenue = sum(from x in g select x.total)
  where count(g) > 10
  order by revenue descending
  select {
    g.shop
    revenue
    orders = count(g)
    paid = count(from x in g where x.status == "paid")
    buyers = count(from x in g where x.status == "paid" select distinct x.customer)
  }
}

query weighted_by_shop() {
  from o in Order
  join c in o.currency
  let net = o.total * c.rate
  group { o.total; c.rate; net } by shop = o.shop.name into g
  order by g.shop
  select {
    g.shop
    weighted = sum(from x in g select x.net)
  }
}

query deliveries_by_shop() {
  from o in Order
  left join d in Delivery on d.order.id == o.id
  group { order_id = o.id; delivery_id = d?.id; carrier = d?.carrier } by o.shop into g
  order by g.shop
  select {
    g.shop
    orders = count(from x in g select distinct x.order_id)
    delivered = count(from x in g where x.delivery_id is not null)
    carriers = count(from x in g where x.delivery_id is not null && x.carrier is not null select distinct x.carrier)
  }
}
```

- **Placement and keys.** `group` appears at most once in a query, after `from`, `join`/`left join`, and pre-group
  `where`/`let`, and before `order by`, `skip`, `take`, and `select` (`ORM615`). A key is `name = expr` or a path taking its
  last member's name (`by o.shop, o.status` gives `g.shop` and `g.status`); duplicate key names are `ORM615`. A to-one
  reference groups by its typed entity key (`g.shop` projects `ShopKey`, compares with keys of the same type, and exposes
  key parts such as `g.shop.id`); to group by a member of its target, write `by shop = o.shop.name`. A `null` key forms
  its own group. `Decimal`, `DateTime`, and text group identically on PostgreSQL and SQLite (including `Decimal` values that
  differ only in scale). Uncomparable types (`Json`, `JsonText`, collections) cannot be keys (`ORM616`).
- **Scope and `HAVING`.** `into g` ends the pre-group row aliases and `let` bindings (`ORM617` if read after it). `where`
  before `group` filters rows (`WHERE`); `where` after `into g` filters groups (`HAVING`) — there is no `having` keyword.
  After `into g`, `where`, `let`, `order by`, `skip`, `take`, `select { … }`, and `select distinct { … }` apply to groups.
- **Aggregates over `g`.** `g` holds the grouped rows and exposes its keys as `g.<key>`. Pass `g` to the aggregate functions:
  `count(g)`, `any(g)`, `sum(from x in g select x.total)` (or `sum(g.each.total)`), `all(from x in g select …)`,
  `count(from x in g where …)`, and `count(from x in g where … select distinct …)`. A query over `g` allows only `where` and
  `select` (and `select distinct` inside `count`); `join`, `let`, `order by`, `skip`, `take`, and nested queries are refused
  (`ORM618`), as is selecting `g` or a query over `g` as a result collection (`ORM617`). Aggregating a row without `group` or
  writing `sum(g.total)` is `ORM619`.
- **The name after `from`.** `from x in g` gives the grouped row a new name, or the one it had: `from o in g` after `group o`. The
  name of another source or of a `let` from before the group is refused (`ORM617`), since `g` does not hold its rows; after
  `group { … }` so is every name from before.
- **Multiple aliases and pre-group `let`.** `group o` keeps one row alias; `group { o.total; c.rate; net }` names the members
  kept from joins or pre-group `let` bindings so `from x in g` reads `x.total`, `x.rate`, and `x.net` (a kept to-one
  reference holds its typed key value; include `shop_id = o.shop.id` if a scalar part is needed inside `from x in g`).
  With a `left join`, unmatched members are `null` and filtered with `where x.delivery_id is not null`.
- **Composition.** `group` works inside parenthesized subqueries (such as `count(from o in Order group o by o.shop into g)`
  or a collection member in `select`), with `stream query`, `into`, optional `when` filters, policies, and session values.
  `group` and `by` remain unreserved names. Row locks are not allowed with `group` (`ORM491`).

## Several Results Without `from`

A query that needs several results at once, or a single aggregate over a table, has no main `from`. Everything is evaluated in
one statement and one round trip, and always gives one row: the generated method returns `ValueTask<{Unit}Result>` (or
`ValueTask<T>` when selecting a single value), not `IAsyncEnumerable`.

**One snapshot.** All the results are read from the same snapshot of the database, on PostgreSQL at any isolation level and on
SQLite, with no transaction to begin: the total counts the rows that the page was taken from, whatever others commit meanwhile.
Two calls are two statements, and may see different data. The exception is what a declared function reads by itself: on
PostgreSQL a `VOLATILE` function, which is the default of `CREATE FUNCTION`, takes a new snapshot for its own queries at
`read committed`. Declare one that only reads as `STABLE`.

<!-- example:uses customer_orders -->
```goql
query orders_page(customer: Uuid, offset: Int, status: String? = null) {
  let matching = (
    from o in Order
    where o.customer.id == customer
    where o.status == status when status
    select { o.id; o.total; o.day; o.open }
  )
  select {
    items = (
      from m in matching
      order by m.day descending
      skip offset
      take 20
      select { m.id; m.total }
    )
    total = count(matching)
    has_open = any(from m in matching where m.open)
  }
}

query order_count(customer: Uuid) {
  select count(from o in Order where o.customer.id == customer)
}
```

- **Write a filter once.** The `let` names the rows that match, and each result reads them: the page and the total cannot disagree.
  A query that others read as their source names the members that it gives (`select { o.id; o.total }`), and those are the ones
  that `m` has; selecting the row (`select o`) is `ORM687`.
- Each selected value may be a query in parentheses (a collection or an aggregate), a call of a declared function, a parameter,
  a `let` defined before `select`, `session.name`, `now()`, or an expression over them.
- Aggregates over no rows follow the rules above: `count` is `0`, `any` is `false`, `all` is `true`, `sum` is `0`, and
  `average`, `min`, and `max` are `null`.
- `into` works on the top-level `select { … }` and on any nested shape or query in parentheses; `into` on a single-value
  `select` is `ORM059`.
- [Optional filters](queries.md#optional-filters) (`when` and `or where`) work inside the parenthesized queries, as in those of any
  query, and so do `group`, `session.x`, and `postgres::policy`.
- Row clauses at the top level (`where`, `join`, `order by`, `skip`, `take`, row locks), `select distinct`, and an empty
  `select { }` are refused (`ORM375`).

## Row Locks

### Claiming rows from a queue in one command

When a worker only needs to claim rows and mark them as taken, an `update` does it in one statement — no separate query and no
explicit transaction required:

<!-- example:goql
entity Job {
  id: Long @primary;
  status: String;
  run_at: DateTime;
  worker: String?;
}
-->
```goql
mutation claim_jobs(count: Int, worker: String) {
  update Job j
  where j.status == "ready"
  order by j.run_at
  take count
  skip locked
  set {
    j.status = "running"
    j.worker = worker
  }
  returning j
}
```

After `where`, an `update` accepts `order by`, `take`, and `skip locked`, each at most once and in that order, before `set { … }`:

- **`take` is required** for `order by` and `skip locked`; `skip <n>` is refused (`ORM650`). `delete` does not take these
  clauses (`ORM650`). `take` takes the same non-negative integer literal or parameter as in a query (a negative parameter throws
  `ArgumentOutOfRangeException` before anything is sent). The words `order`, `by`, `take`, `skip`, and `locked` stay free as names.
- **Return type.** Without `returning`, the method returns `ValueTask<int>` (rows updated), like any `update`. With `returning`,
  it returns `ValueTask<IReadOnlyList<T>>` — for `take 1` too — empty when nothing matched. The order of the returned list is not
  promised. `take 1` with `returning one` gives the row or `null`.
- **What PostgreSQL does.** Goodb selects the primary keys of the chosen rows in a `WITH … AS MATERIALIZED` CTE with
  `FOR UPDATE` (and `SKIP LOCKED` when written) and joins the `UPDATE` back on the full primary key, so PostgreSQL never updates
  more than `take` rows. No transaction is needed. Without `skip locked`, the statement waits for a row held by another
  transaction; PostgreSQL then re-evaluates `where` on that row, and one that no longer matches is left out for the next that
  does. The rows are ordered before they are locked, so a row whose `order by` value changed while the statement waited keeps
  the place that it had. The rows are chosen under the table's row-level security policies (requiring both `SELECT` and
  `UPDATE`), and `@concurrency` members increment as in any `update`.
- **SQLite.** `take` (with or without `order by`) works in one statement. `skip locked` throws `NotSupportedException` on a
  SQLite session before anything is sent, and is a build error (`ORM654`) only where `GoodbDatabases` is `Sqlite` alone.
- **Not with** `matched by … else insert` (`ORM651`), an assignment to a collection with `table:` (`ORM652`), or an entity
  without a primary key (`ORM653`). Inside a `with` binding, a bounded `update` without `returning` binds its `Int` count; with
  `returning` it returns a list and cannot be bound (`ORM045`), and with `take 1` and `returning one` it binds that value.

### Row locks in a query (`lock`)

When your code needs to inspect or work on the locked rows **between** reading and writing them inside one transaction, lock the
rows in a query instead. PostgreSQL only.

<!-- example:goql
entity Owner {
  id: Long @primary;
}
entity Job {
  id: Long @primary;
  taken_on: DateTime?;
  owner: Owner;
}
-->
```goql
query take_jobs(count: Int) {
  from j in Job
  where j.taken_on is null
  order by j.id
  take count
  lock j to update skip locked
  lock j.owner to keep skip locked
  select j
}
```

Each line locks one row and says what the row is for. The lines stand after `take` and before `select`, and each ends with
nothing, `skip locked` or `nowait`. Their words are not reserved: a row, a member or a parameter may be called `lock` or `keep`.

| You will | Write | Meanwhile another transaction | In PostgreSQL |
| --- | --- | --- | --- |
| Delete the row, or change its key | `to delete` | Cannot lock or write it, nor insert a row that refers to it. | `FOR UPDATE` |
| Update the row | `to update` | Cannot write it, but inserts rows that refer to it. | `FOR NO KEY UPDATE` |
| Read it, and have it stay as it is | `to read` | Reads it with `to read` or `to keep` too, and cannot write it. | `FOR SHARE` |
| Have it stay there, with its key | `to keep` | Updates its other columns, and cannot delete it. | `FOR KEY SHARE` |

Take the weakest that does the work. `to delete` on a queue makes every insert that refers to a job wait, and on a row that many
others refer to, as an owner, it lets one worker run at a time. A plain read takes no lock and waits for none of them.

**Which rows.** The alias of `from` or of a `join`, or a path of references from one of them, as `j.owner` or `j.owner.team`.
The row of a path is joined once, also where the query reads it. What no line names is not locked: neither what
navigations, joins and collections read, nor the row of `from`. These are refused (`ORM493`):

- The row of a `left join`, and an optional reference, which may be missing. Lock that row in a query of its own.
- A row that is locked twice, also where one line names it by its alias and the other by a path.

With `take` and collections, the rows of the page are locked.

**Rows chosen by other rows.** `any(…)` and `all(…)`, and their `!`, may stand in the `where` of a query that locks, over
an entity or a collection, one in another, and with a list parameter read by `in`. They are the `EXISTS` of any query, and
**only the rows that a `lock` names are locked, not those that `any` and `all` look at**:

<!-- example:goql
entity Job {
  id: Long @primary;
}
entity Attempt {
  id: Long @primary;
  job: Job;
}
-->
```goql
query stale_jobs(count: Int) {
  from j in Job
  where !any(from a in Attempt where a.job.id == j.id)
  order by j.id
  take count
  lock j to update skip locked
  select j
}
```

Another transaction may write the rows of `Attempt` while the jobs are held. Where the rule must hold against that, lock a
row that its writers lock too, or use the `serializable` isolation level.

**Several locks are more ways to a deadlock.** Two transactions that lock the same rows in another order wait for each other, and
PostgreSQL ends one of them (`40P01`). Lock in the same order everywhere, with the same `order by`, or write `skip locked` or
`nowait`, which do not wait. For each row of the result the lines lock in the order that they are written: where a later line passes
over the row with `skip locked`, what the earlier lines locked stays locked until the transaction ends.

**A transaction is needed.** Outside one the lock would end with the statement, so the method throws
`InvalidOperationException` before anything is sent. So does a stream that is read after its transaction ended. A
transaction that was given to the session with its connection counts as well.

```csharp
await using var transaction = await session.BeginTransactionAsync();

foreach (var job in await session.TakeJobs(10))
{
    // … mark it as taken, in the same transaction
}

await transaction.CommitAsync();
```

**What PostgreSQL does.**

- Without `skip locked` or `nowait`, the query waits for the transaction that holds a row.
- After that wait, at `read committed`, it reads the locked row **again** and checks the `where` on its new values, but it
  does **not** read again the rows that `any` and `all` look at: what was committed to them while the query waited, as a row
  that was added or deleted, is not seen.
- `nowait` fails with the `PostgresException` of the driver, `SqlState` `55P03`, and the transaction can only be rolled back.
- `skip locked` leaves out the rows that others hold, so it gives an incomplete view of the table **on purpose**: use it for a
  queue, not for a report.
- At `read committed`, a query with `order by` and a lock can return rows out of order: it sorts them, then waits for a lock
  and reads the row as it is by then.
- A collection read beside a locked row is read as of the start of the statement.
- The role needs the `UPDATE` privilege, and with row level security the rows must also pass the policies of `update`; the
  others are not returned. `to read` and `to keep` ask the same.

**SQLite** has no row lock: the method throws `NotSupportedException` there. A project whose `GoodbDatabases` is
`Sqlite` alone does not build (`ORM494`). The packages that it references do not count.

**Not with** `select distinct`, `group`, an aggregate (`count`, `sum`, `average`, `min`, `max`; also `any` and `all`
outside the `where`, as in `select`, `order by`, `let` or the `on` of a `join`), `skip` (PostgreSQL would
also lock the rows that it passes over), a clause after `take` (all `ORM491`), a query in parentheses or a mutation
(`ORM492`). How many values a [column holds](references-and-collections.md#collections-of-values) (`count(j.tags)`) is no aggregate, and may be asked.
