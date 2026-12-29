# Collections And Records

For who changes `Set`, `List`, `Bag`, `Map` and records. There are three kinds of collection, and most mistakes are a
rule written for one of them only.

| Kind | Where it is | Specification |
| --- | --- | --- |
| Of entities | The table of the target | [034](../specs/034-collections/spec.md) |
| Of values | One column of the owner | [037](../specs/037-value-collections/spec.md) |
| Of values, with `table:` | A table of its own | [048](../specs/048-collection-tables/spec.md) |

- Ask `CollectionStorage` where a collection is, and `ValueStorage` where the values of one are. Do not look at the
  type.
- A collection with a table is an `EntityModel` that no file declares (`CollectionTables`). Its `position`, `key` and
  reference to the owner are read and never written.
- `ValueCollectionType` says what is a collection of values, and `ValueCollectionJson` is the one codec of its JSON, for
  both providers and for migrations.
- A change of a collection of values is one statement over the stored value. Do not read it, change it in C# and write
  it back.
- A shape of a `Set` has to select the key of its elements, by which the set compares them (`SetShapeRules`,
  `KeyedSet<T>`).
- With `index:`, an `insert` that leaves the member out computes the next position (`NextPositionValue`). Nothing else
  maintains positions: a removed item leaves a gap.
- A collection is read as one array for each column (`ICollectionReader`,
  [018](../specs/018-typed-collections/spec.md)): typed arrays on PostgreSQL, JSON arrays on SQLite. The SQL is compiled
  in the applications, so another format breaks those that were built before.
- `Bytes` inside JSON on SQLite is hexadecimal text, and a missing value stays `null`
  ([054](../specs/054-bytes/spec.md)).
- A `record` has members and no table ([055](../specs/055-records/spec.md)). A list of them is one parameter for each
  column, `unnest` on PostgreSQL and `json_each` on SQLite (`InsertedRows`, `RowValueExpr`).
