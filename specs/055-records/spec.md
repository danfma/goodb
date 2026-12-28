# Feature Specification: Records, And An Insert From A List Of Them

**Feature Branch**: `055-records`

**Created**: 2026-12-27

**Status**: Draft

**Amends**: [048](../048-collection-tables/spec.md), [023](../023-upsert/spec.md)

## Context

A mutation writes one row. Writing many is a loop of calls, one round trip for each, and no list of them can be passed
in. A `record` is the type of one item of such a list.

```goql
record NewShift {
  id: Uuid;
  name: String;
  starts_at: Time;
  ends_at: Time?;
}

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

mutation add_shift(venue: Venue, shift: NewShift) {
  insert VenueShift s { s.id = shift.id  s.venue = venue  s.name = shift.name  s.starts_at = shift.starts_at }
}
```

## The word

- **FR-001**: The declaration that 048 called `struct` is `record`, everywhere. It was never released: `struct` is
  `ORM440`, which names `record`, and the declaration is read as one. `record` is a word only where a declaration or the
  element type of a migration starts; a member, a parameter or an alias of a row may be named `record`.

## Records

- **FR-002**: `record Name [extending Trait, …] { member; … }` is a type with members and no table, key or life of its
  own. It is declared at the level of a module and serves every file of it, whichever declares it. It takes no annotation
  of its own, and its name is one in its module (`ORM131`).
- **FR-003**: `extending` takes the members of a `trait`, as an entity does: the trait is declared before the record, in
  the same file, and a member that two bring is `ORM034`. A record extends traits only, and nothing extends a record.
- **FR-004**: A member is a value (a value type or a scalar, `@csharp` and `@postgres::column_type` included, `?` for
  one that may be absent), or a reference to an entity **with a composite key**, which holds that key
  (`venue: Venue` is a `VenueKey`, `Venue?` a `VenueKey?`). The name is resolved as every other name since 049: in its
  own module first over all its files, then in the project, with `module.Name` where needed (`ORM043` when ambiguous,
  `ORM002` when nowhere). A reference to an entity with one key member is `ORM413`: it is written as that value
  (`venue_id: Uuid`). A collection, a value collection, another record, `@primary`, `@unique`, `@generated`,
  `@concurrency` and `@default` are `ORM413`; a `trait` is `ORM324` and an `abstract entity` is `ORM096`.
- **FR-005**: `@column`, `@max_length`, `@check` and the other constraints say what a column is. They apply where a record
  is stored (048) and say nothing of a parameter: the constraints of the entity that is written apply.
- **FR-006**: A record that holds a reference cannot be the item of a collection with `table:` (`ORM414`): that table
  does not hold keys yet. 048 FR-010 no longer asks that the record be of the file of the collection.
- **FR-007**: In C# a record is a `sealed partial record`, `public` or as `GoodbAccessibility` says (060), of the namespace of its file, with a positional
  constructor in the order in which the members are declared in the file, those of traits where the traits are.

## A record as a parameter

- **FR-008**: A parameter of a **mutation** is `Record` or `List<Record>`, in C# `Record` and
  `IReadOnlyList<Record>`. A record is not `optional`, and there is no `Set`, `Bag` or `Map` of records as a parameter,
  except where 048 writes a whole collection with `table:` of that record. A `Record?` may be declared (048); no member of one is read (`ORM441`). The rules that already refuse these say so:
  an `optional` parameter of a mutation is `ORM062`, a `Bag` of a record `ORM330`.
- **FR-009**: `shift.member` is the value of a member of a record parameter, wherever a parameter of that type can be
  written in a mutation, and a reference member is a key, as a composite key parameter is. A member that the record does
  not have is `ORM444`. The record itself is no value (`ORM441`). A query reads no member of a record parameter
  (`ORM441`), and takes a record only as 048 does; one that it declares and never reads is not reported.
- **FR-010**: A member that may be absent is only assigned to what may be absent (`ORM058`).

## An insert from a list

- **FR-011**: `insert E a from row in list { … }` writes one row for each item of `list`, which MUST be a parameter of
  type `List<Record>`; anything else, a list of plain values included, is `ORM442`. `row` is a name of the mutation,
  which no parameter, binding or alias has. `row.member` is a member of the item. The block assigns what that of a plain
  `insert` assigns, and `@default`, `@generated`, `overwrite`, versions, session values and policies are those of a plain
  `insert`.
- **FR-012**: It is **one statement of a fixed text**, however many rows. PostgreSQL:
  `INSERT … SELECT … FROM unnest($1, $2, …) WITH ORDINALITY`, one typed array for each member that is used (and
  one for each part of a key). SQLite: one JSON array for each, `json_each($1)` joined to the others by the place of the
  item, as 048 writes the items of a collection. The join is in a subquery with `LIMIT -1`, which SQLite does not flatten:
  beside a window function it would read every array once for each row, and 20 000 rows took 41 s. A record of which more than 64 columns are used is
  `ORM443`, since SQLite joins no more; so is an insert that assigns no member of the item, since no list would then say
  how many rows there are. No SQL is built at run time and nothing is boxed.
- **FR-013**: An empty list writes no row and is no error: nothing is sent, neither the statement nor a session value.
  In a `with`, the statement that only counts is sent with the batch it belongs to, and writes no row.
  A null list or a null item throws `ArgumentNullException` before anything is sent.
- **FR-014**: Without `returning` the result is `ValueTask<int>`, the number of rows written. With `returning`, it is
  `ValueTask<IReadOnlyList<T>>`, written once when awaited, and without `order by row` (080) **the order of the rows is
  not promised**: take the key along, or write `returning … order by row` to guarantee the order of the list.
  A failure while a row is read fails the call and forbids the commit of an active session transaction.
- **FR-015**: A position that an insert computes (034 `index:`) follows the order of the list, for each owner: the
  highest of the owner plus 1, then the items of that owner in turn. Two inserts at once may take the same positions, as
  two plain inserts may (034 FR-026); a `@unique` over the owner and the position refuses the second, whole.
- **FR-016**: A shared part of a key (040) that differs from what the row holds refuses the whole statement, and no row
  is written, as for a plain insert (`SharedPartMismatchException`).
- **FR-017**: `on conflict (…) ignore` and `update` apply to each item. In the `update` block `row.member` is the value
  that the item would have written (`excluded`), so the member MUST be one that the insert assigns as it is, to a column of its type,
  (`s.name = row.name`), else `ORM445`; a reference that shares members of the row (040) is not read there. Parameters and the stored row are read as in a plain insert.
- **FR-018**: One key twice in the list with `update` is refused: PostgreSQL by itself (`21000`), and SQLite by a test
  in the statement that counts the items of each conflict key, of those in the index where it is partial (063). Both write no row. With `ignore` the first item that is
  met stays.
- **FR-019**: In a mutation with `with` it stands after the insert of its parent. Before the last command (070) what it
  returns is dropped. A binding does not hold many rows (`ORM443`). One that only counts goes in the batch of
  its parent (053), one round trip for both; one with `returning` is sent by itself, since a batch reads one row of each
  statement. With `returning` in a block `atomic`, the rows are read before it commits and returned after as
  `IReadOnlyList<T>`.
- **FR-020**: It writes no collection with `table:` (048), has no `for`, and is not written in a migration (`ORM443`).

### Measured

arm64, 4 cores, a local server; a transaction that is rolled back. One statement against a loop of inserts:
PostgreSQL 0.50/0.22 ms (1 row), 0.99/12 ms (100), 46/1 121 ms (10 000); SQLite in memory 0.12/0.07 ms,
0.42/1.6 ms, 42/155 ms. At 10 000 rows the list allocates 1.5 MB on PostgreSQL and 10 MB on SQLite, the loop 33 and
34 MB. No other form of the SQLite statement was measured.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM440 | `struct`, which is called `record` |
| ORM441 | A record where it cannot be: as a value, or a member read in a query |
| ORM442 | `from … in` over something that is no parameter of a list of records |
| ORM443 | An insert from a list that cannot be: in a binding, in a migration, with a collection with `table:`, or of too many columns |
| ORM444 | A record has no such member |
| ORM445 | A member of an item read by `on conflict … update` that the insert does not assign as it is |

## Cross-file and cross-module resolution (049)

A member of a `record` resolves its type across files and modules through `SchemaLinker` just like a member of an
entity:

- In its own module first (over all files of the module), then in the project; `module.Name` qualifies a target when
  needed, and an ambiguous name reports `ORM043` (never a trailing `ORM002`).
- File order does not matter, and files whose records and entities refer to each other compile cleanly.
- In C#, a composite-key member emits the bare `<Entity>Key` when the entity is in the same namespace (keeping
  single-file output byte-identical) and `global::<Namespace>.<Entity>Key` when the entity is in another namespace.
- Incremental cacheability is preserved: entities reached by a record carry only their declaring file path (not source
  spans), so edits in unrelated files or line moves above a referenced entity do not regenerate the record's file.

## Out of scope

A list of plain values as the source of rows, `select` as the source, `update` or `delete` from a list, many rows of a
collection with `table:` for each item, records in records.

## Not now, and what of this they would reuse

- **A record as a member of an entity**, its columns in the table of the owner: the declaration and its rules (FR-002 to
  FR-005, `@column` and the constraints included), the composition with traits, the C# record, and the naming of the
  columns of a record that 048 has. It adds a prefix for the columns, and what an absent record is.
- **Closed families of records** (a union): the same declaration with a list of cases, the C# records under one abstract
  record, and the lists of an insert from a list, with one more for which case each item is. The columns of a member of
  an entity would take a discriminator.
