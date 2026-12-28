# Feature Specification: A Collection Can Have A Table Of Its Own

**Feature Branch**: `048-collection-tables`

**Created**: 2026-12-26

**Status**: Implemented

**Amends**: [034](../034-collections/spec.md), [037](../037-value-collections/spec.md),
[031](../031-migration-language/spec.md)

## Context

A collection of values is one column of its owner (037). It cannot be indexed item by item, has no constraint over an
item, and grows the row of its owner. `table:` gives it a table of its own, which the collection declares; a `record`
says the members of an item that is more than one value.

```goql
scalar Locale extending String;

record Address {
  street: String;
  number: Int;
  zip: String @column("zip_code");
}

entity Product {
  id: Long @primary;
  titles: Map<Locale, String>(table: "product_titles", owner: "prod_ref", key: "locale", value: "text");
}

entity Customer {
  id: Long @primary;
  addresses: List<Address>(table: "customer_addresses", index: "seq");
}
```

## Words

- **Storage** of a collection: a *column* of its owner (037), a *table* of its own (this feature), or the table of an
  *entity* (030, 034). The model keeps it as one thing; nothing decides it from the text of a type.
- **Collection table**: the table of a collection with `table:`. Its rows are *items*. It is not an entity: it has no
  type, no key of its own and no life beyond its owner.

## Requirements

### Declaration

- **FR-001**: In the parentheses of a collection, a name **in quotes** is a name in the database, and a name without
  quotes is a member of an entity (034). A collection with `table:` takes names in quotes only.
- **FR-002**: The options of a collection with `table:` are:

  | Option | Names | `Set` | `List` | `Map` | Default |
  | --- | --- | --- | --- | --- | --- |
  | `table` | the table | yes | yes | yes | required |
  | `schema` | its database schema | yes | yes | yes | that of the module |
  | `owner` | the column of the key of the owner | yes | yes | yes | `<owner>_id` |
  | `key` | the column of the key | | | yes | `key` |
  | `index` | the column of the position | | yes | | `position` |
  | `value` | the column of the value | values | values | values | `value` |

  `value:` is refused over a `record`, which names its own columns. Anything else (`order:`, `start:`, `inverse:`, a
  name without quotes, an option twice) is `ORM410`. `schema:` without `table:` is an unknown option (`ORM300`).
- **FR-003**: `<owner>_id` is what a reference to the owner, named after the owner entity, would have: the naming
  convention applies, and a key of several columns gives one column for each (`order_line_order_id`,
  `order_line_number`). `key`, `position` and `value` are read as member names under the convention.
  `owner:` names one column, so it is refused (`ORM410`) where the key of the owner has several.
- **FR-004**: The primary key is the owner columns and then: the key (`Map`), the position (`List`), the value (`Set`).
- On SQLite, which has no schemas, a table named by `table:` is that name alone, as one named by `@table`; two
  modules that name one table are `ORM013`.
- **FR-005**: A `Bag` with `table:` is `ORM411`: nothing tells two equal items of one owner apart, so the table could
  have no primary key and a row could not be named to remove one of two.
- **FR-006**: The element of a `Set` or `List`, and the value of a `Map`, is a value type that a collection of values
  accepts (037 FR-001), a scalar over one, or, for a `List` and a `Map`, a `record`. The key of a `Map` is a type that
  037 FR-002 accepts. A scalar **with constraints** is `ORM331`, as in 037: a migration has no place to write the
  constraint of an item. An optional element is `ORM333`.
- **FR-007**: An entity as element or key is `ORM412`: many-to-many (`value:` naming an entity, `inverse:`) does not exist
  yet.
- **FR-008**: The owner MUST have a primary key (`ORM415`). The table, its columns and its constraints follow the rules of
  names of any table (`ORM013`, `ORM341`, `ORM032`).
- **FR-008a**: The members of the table MUST have distinct names (`ORM416`): the reference to the owner is named after it,
  so an entity `Position`, `Key` or `Value`, or a member of a `record` named as the owner or as `position`/`key`, can meet one.

- **FR-008b**: The class that creates a collection table is named `<Owner>_<member>TableBinding`, and its generated file
  after the owner and the member. Where another collection table, an entity or a binding would be generated under the
  same name, or the file name differs from another in case alone, the build says `ORM548` at the later declaration,
  naming both (`Product.tags_old` beside `Product_tags.old`; `titles` beside `Titles`; `Product.tags` beside an entity
  `Product_tagsTable`). It compares what is generated, not the names of the tables.

### `record`

The word was `struct` in the design of this feature and was never released: [055](../055-records/spec.md) calls it
`record`, and `struct` is `ORM440`.

- **FR-009**: `record Name { member; … }` declares value members. It takes no annotation of its own. A member takes the
  annotations of a value that an entity takes (`@column`, `@max_length`, `@check`, `?`, …). `@primary`, `@unique`,
  `@generated`, `@concurrency`, `@default`, a reference to an entity with one key member (055 FR-004), a collection and
  another `record` are `ORM413`, as are an empty body and two records of one name in a file.
  A member that has the name of a column beside it (`key` in a `Map`, `position` in a `List`, or the name of the
  reference to the owner, as `order` for `Order`) is `ORM413` too: the member is named otherwise, and its column with
  `@column`.
- **FR-009a**: The name of a `record` is one in its module (`ORM131`), and the names of its members are held to what a
  record takes (`ORM115`, `ORM028`). A `JsonText` member is not compared, so `-=` and `Contains` of such an item are
  refused.
- **FR-009c**: The name of a `record` is not that of a value type (`ORM413`).
- **FR-009b**: A `record` has at most 63 members (`ORM413`): a write joins one list for each, and SQLite joins 64.
- **FR-010**: A `record` is for collections with `table:` and, since [055](../055-records/spec.md), for parameters of
  mutations; it serves every file of its module. A member of that type outside a collection with `table:`, and a
  collection of it without `table:`, is `ORM414`, as is the collection of a record that holds a reference. A `Set` of a `record` is `ORM414`: every member would have to be
  in its key.
- **FR-011**: In C# a `record` is a `sealed partial record` of the namespace of its file, `public` or as
  `GoodbAccessibility` says (060), with a positional constructor in the order of the members.

### C#, and reading

- **FR-012**: A collection with `table:` is **not a member of the entity class**, as a collection of entities is not: a full
  entity (`select p`, `returning`, the binding) does not read it, so that reading a row never joins. It is read in a shape.
- **FR-013**: In a shape, `titles` alone is the whole collection: `IReadOnlySet<V>`, `IReadOnlyList<V>` or
  `IReadOnlyDictionary<K, V>`, `V` being the C# type of the value or the record of the `record`. A `List` comes in the
  order of its position. A `List` or a `Map` of a `record` takes a shape of its members too
  (`addresses: { street, zip }`).
- **FR-014**: The read is that of a collection of entities (018): one round trip, typed arrays on PostgreSQL, JSON arrays
  on SQLite.
- **FR-015**: `Any(x => …)`, `All(x => …)` and `Count()` read the rows of the owner; `x` is the value of a collection of
  values, and the item, with its members, of a `record`. `Contains(v)` and `v in` are `Any(x => x == v)`, and
  `ContainsKey(k)` asks for a row with the key; the value sought follows 037 FR-022 to FR-024.

- **FR-032**: The columns that the table has for itself are **implicit members** of an item, and a query uses them wherever it
  names a member of the item: `position` (a `List`, whatever `index:` calls the column), `key` (a `Map`, whatever `key:` calls
  it) and the reference back to the owner, named after the owner entity in lower camel case. They can be filtered by in `Any`
  and `All` and taken by a shape of the items (`addresses: { street, position, customer: { id } }`). A query has no way to
  order the items of one owner otherwise than by their position, and none is added. `position` is an **order**, not an index
  from 0: `-=` leaves gaps (FR-019). A mutation writes none of these, and a collection of plain values names no member.

### Writing

- **FR-016**: The spellings are those of 037: `=` with a parameter of the collection type (`List<V>`, `Set<V>`,
  `Map<K, V>`, `List<Address>`, `Map<K, Address>`), `+=` and `-=` with one item or a collection, `p.titles[key] = value`
  and `p.titles -= key`. `Address` and those collections of it are types of a parameter.
- **FR-017**: A command that changes a collection table runs, in one transaction (its own, or the one of the session or of
  the block `atomic` that holds it, 070):
  1. one statement over the owner, which **locks** its rows and returns their keys: the `update` of what else it assigns,
     which adds 1 to a `@concurrency` member, or else a locking `select` with the filter of the command;
  2. the statements over the collection tables, of every owner and every collection, in one batch (053): one round trip
     on PostgreSQL, whatever the number of the owners. Without an owner there is none.

  Such a command is a run by itself among the statements of a `with` block: what comes before it and after it is batched
  apart (`StatementRuns`).

  The lock is taken in an earlier statement so that, at the default isolation level of PostgreSQL, what follows sees what
  another command committed while this one waited: two appends to a `List` both stay. When the filter includes a version
  that another command changed, no row is locked and nothing is written.
- **FR-017a**: A command that fails in a statement over the items, in a transaction of the session, leaves that
  transaction uncommittable, as any failed call does: what the earlier statements of the command wrote goes with the
  rollback. Outside a transaction, and as a savepoint in a transaction of the application (051), the command undoes itself.
- **FR-018**: `=` removes the items that are not in the new collection and then inserts or updates the rest, in two
  statements: a `delete` and an `insert` of one statement would meet the rows that are being deleted and fail on the
  key.
- **FR-018a**: Two keys of a `Map` that are one at the stored precision, the microsecond, are refused before the first
  statement, as in a column (037).
- **FR-019**: `+=` adds what a `Set` does not have, and appends to a `List` after its highest position; `-=` removes every
  item that is equal (all members of a `record`, NULL being equal to NULL); a gap stays in the positions (034 FR-025).
  A `List` that is written whole has the positions 0, 1, 2, ….
- **FR-020**: A command that changes a collection table of an owner with `@concurrency` adds 1 to its version once,
  whether or not an item changed.
- **FR-021**: The result of an `update` is what it was: the rows of the owner that were matched.
- **FR-022**: An `insert` may assign a whole collection; a collection it leaves out is empty. `+=`, `-=`, `[key]` in an
  `insert`, and any assignment of a collection table in an `insert` with `on conflict` or in its `update`, fail the build.
- **FR-023**: Deleting an owner deletes its items: the foreign key to the owner is `ON DELETE CASCADE`. It says nothing of
  an update, so the key of an owner that has items does not change. No other foreign key that Goodb writes changes.

### Beside the features that landed with it

- **FR-029**: The collection table of an owner with a policy (041) has a policy of its own,
  `{table}_policy`: a row is reached only where the row of its owner is, which PostgreSQL asks under the policy of the
  owner, for reads and writes. It holds everywhere when a policy of the owner does (`@policy`), so SQLite refuses the
  table then. It is created, compared, changed and dropped by migrations with that of the owner.
  An owner that has a policy for one command (`for:`, 069) takes no collection with `table:` (`ORM552`), in a schema and
  in a migration. The policy of the items asks for the row of the owner, which PostgreSQL answers under the `select`
  policies of the owner, whatever the command over the items is: a role with `for: "select"` alone, which may only read
  the owners, would write and delete the items of all of them.
- **FR-029a**: An `external entity` (049) takes no collection with `table:` (`ORM410`), in a schema and in a migration:
  Goodb creates nothing for it, and a collection with a table is a table that Goodb makes and keeps.
- **FR-029b**: Across modules (049), a collection inherited from an abstract entity of another module belongs to the module of
  the entity that extends it, and its `record` is that of the declaring module. A unit takes such a `record` as a parameter
  by name, or with its module where the name alone means something else. A role policy (065) of the owner lets the same role
  into the table of the items.
- **FR-030**: An element or a key that is a scalar with `@csharp` (045) is `ORM396`, and one with
  `@postgres::column_type` (044) is `ORM393`, as in a collection of values. The members of a `record` take both.
- **FR-031**: `map[key]` (047) over a collection table is `ORM405`.

### Schema and migrations

- **FR-024**: The collection table is part of the schema as any table: `CREATE TABLE`, the schema snapshot, `baseline`,
  the comparison with an existing database.
- **FR-025**: A migration writes the member as the schema does, the `record` of its item written out where it stands:
  `addresses: List<record { street: String; }>(table: "customer_addresses");`. Replay derives the table.
- **FR-025a**: A data statement of a migration does not write a collection table, whose items take statements of their
  own for each row of the owner: it is `ORM239`, and the file writes it with `sql`.
- **FR-026**: `migration create` writes `add` for a new collection table, and `alter` for one whose options or `record`
  changed: a column that changes name keeps its data. A member of a `record` that leaves is dropped only by a file that
  says so: `create` writes a `todo;` for it, as for a collection that leaves (FR-027) and for a change that the rows cannot
  follow. A required member added to a `record` is one. There is no `keep` of a collection table.
- **FR-026b**: A member of a `record` that changes its name over the same column is one that leaves and one that comes. When
  nothing else changed, `create` leaves a `todo;` with the `declare` that keeps the values. A `@check` that names the
  member is something else that changed.
- **FR-026a**: A member that takes the table of another, and an entity that takes that of another of its kind of table,
  are left as a `rename` for a person to write. Any other name that a table still has, of an entity or of a collection,
  is left as a `todo;`: it is renamed or dropped in a migration before, or another name is taken.
- **FR-027**: A collection table that left the schema is dropped only by `drop`, which `apply` runs with
  `--allow-destructive`.
- **FR-028**: Turning a column of 037 into a collection table, or back, moves data that no statement of the tool can
  derive: `create` refuses it (`ORM418`) and says what to write by hand.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM410 | An option that a collection with `table:` does not take, or a name without quotes |
| ORM411 | A `Bag` with `table:` |
| ORM412 | An entity as item or key of a collection with `table:`, which does not exist yet |
| ORM413 | A `record` that declares what a `record` cannot |
| ORM414 | A `record` outside a collection with `table:`, or in a `Set` |
| ORM415 | A collection with `table:` of an owner without a primary key |
| ORM416 | Two members of the collection's table with one name, as an owner `Position` of a `List` gives |
| ORM418 | A change between a column and a table, which `create` does not derive |
| ORM552 | A collection with `table:` of an owner with a policy for one command (069) |
| ORM548 | Two generated names that are one: the classes that create collection tables are `<Owner>_<member>TableBinding` |
| ORM440 | `struct`, which is called `record` (055) |

## Open

- Whether the policies of the items should be written for each command, from those of the owner, so that `ORM552` goes: the
  condition of the policy of the owner for that command would have to stand in the question about the owner.
- Whether a position that a user declares should be the only one that can be written. Today no mutation writes a position of
  a collection table.
- What moving an item of a `List` in the database would need: the primary key holds the position, so a move is an update of
  several keys that must not meet on the way (a deferred constraint on PostgreSQL, two steps through unused positions on
  SQLite), under the lock of the owner that FR-017 takes.

## Out of scope

Many-to-many (`value:` naming an entity, `inverse:`), `from:` (047), reading one item (`p.titles[locale]`, 047),
a `Set` of a `record`, a `record` as a member of an entity (055 says what it would reuse), indexes declared in the schema, moving items of a `List`.
