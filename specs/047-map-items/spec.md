# Feature Specification: One Item Of A Map, And Collections Of Values Read From An Entity

**Feature Branch**: `047-map-items`

**Created**: 2026-12-26

**Status**: Draft

**Amends**: [034](../034-collections/spec.md), [037](../037-value-collections/spec.md), [026](../026-let-and-subqueries/spec.md)

## Context

A `Map` can be read whole, searched with `ContainsKey` and written one item at a time, but no query reads one item of it.
A collection of values can be a column of its owner (037), but not the values that the rows of another table hold.

```goql
entity Product {
  id: Long @primary;
  titles: Map<String, ProductTitle>(key: locale);
  labels: Map<String, String>;
  names: Map<String, String>(from: ProductTitle, key: locale, value: text);
  locales: Set<String>(from: ProductTitle, value: locale);
}

@unique(product, locale)
entity ProductTitle {
  id: Long @primary;
  product: Product;
  locale: String;
  text: String;
}
```

```goql
query titled(locale: String) {
  from p in Product
  let title = p.titles[locale]
  where p.labels[locale] == "new" || title?.text == "x"
  select p {
    id,
    names,
    heading = title { text },
    label = p.labels[locale]
  }
}
```

## Requirements

### One item

- **FR-001**: `map[key]` reads one item of a `Map`, in a query, and, for a column of values, in the expressions of a `mutation`.
  The receiver is a collection of the row, by its path or through a `let`. The item is always optional: there may be none.
- **FR-002**: The key is any expression of the type of the key of the map. A literal or a value of another type is refused with the
  message of a comparison. A key that is NULL, or that the map does not hold, gives no item.
- **FR-003**: `list[n]` does not exist, on purpose: with holes in the numbers, `n` would be now the position and now the index
  (`ORM405`). A `Set` and a `Bag` have no keys (`ORM405`), and neither has a value that is no collection.
- **FR-004**: The item of a `Map` of entities (`key:`) is the entity. It is read by a `LEFT JOIN` on the owner and the key, so the
  index of the unique set that the map needs serves it. All reads of one item (the same map of the same row and the same key) are
  one join. In a condition with `when`, which can be left out of the statement, it is a subquery of one row instead.
- **FR-005**: A member of the item of a `Map` of entities is written `map[key]?.member` (`ORM405` without `?.`). `map[key] is null`
  and `is not null` test whether there is such an item. The item alone is not a value of an expression (`ORM405`).
- **FR-006**: In the result, `name = map[key]` is the entity, and `name = map[key] { … }` its shape, with `into` as any nested
  object has it; both are `null` without an item. `let x = map[key]` names the item, and `x?.member`, `x is null`, `name = x`
  and `name = x { … }` are written as above.
- **FR-007**: The item of a `Map` of values is the value of that key: `->>` of the `jsonb` on PostgreSQL, a function of the
  provider on SQLite, typed as the value of the map. It is used as an optional member is: `.` for its methods (`?.` there is
  `ORM142`), `??`, `is null`, `== x`. A value map holds no NULL, so `is null` says that the key is not there.
- **FR-008**: The item of a `Map` whose values are read from an entity (`from:`) is that value, read by the join of FR-004.
- **FR-009**: Writing one item stays as 037 says (`p.labels[key] = value`); its `[key]` and that of a read are read by one parser.

### `from:`

- **FR-010**: `name: Set<V>(from: Entity, value: member)`, `List<V>`, `Bag<V>` and `Map<K, V>(from: Entity, key: member, value: member)`
  are collections of values that the rows of `Entity` hold. `from:` takes the name of an entity, `value:` and `key:` members of it,
  without quotes. `owner:`, `order:`, `index:` and `start:` are those of a collection of entities, with the same rules.
- **FR-011**: The collection has no column and no table: it is relationship metadata, as a collection of entities is. It is not a
  member of the class of its entity, and `select p` does not have it; a shape, a composition, `let` and the methods read it.
- **FR-012**: `V` and `K` are the types that 037 accepts (`ORM330`, `ORM331`). `value:` MUST name a required value member of the
  entity whose type is `V` (`ORM407`); `key:` follows the rules of the key of a `Map` of entities (`ORM178`, `ORM179`, `ORM180`,
  the unique set over the owner and the key included). `value:` without `from:`, `from:` without `value:`, a `value:` on a `Map`
  of entities and `key:` on a `Set` are `ORM406`.
- **FR-013**: A `Set` reads each value once (`SELECT DISTINCT`): in a set of values the value is the key. A `List` and a `Bag`
  keep the repeats. A `Map` whose key repeats fails in the read, as a `Map` of entities does.
- **FR-014**: In a result it has the C# type of 037 (`IReadOnlySet<V>`, `IReadOnlyList<V>`, `IReadOnlyDictionary<K, V>`), empty
  when there are none, never null.
- **FR-015**: `Any`, `All`, `Count`, `Sum`, `Average`, `Min`, `Max` (their lambda takes one value), `Contains`, `in`,
  `ContainsKey` and `map[key]` work over it. `Contains` and `ContainsKey` are `EXISTS` over the rows of `Entity`. A shape of it
  is written bare (`names`): its values have no members, so `names: { … }` and `names: member` are `ORM409`. A query in parentheses of
  one's own over it (`(from n in p.names select n)`) is refused (`ORM143`): there is no row to name.
- **FR-016**: It only reads. A `mutation` that assigns it, adds to it, removes from it or sets an item of it is refused
  (`ORM408`), and the message names the entity to write to.
- **FR-017**: Nothing is created for it: adding or removing one writes no migration.

### Where a collection of values is stored

The model keeps it as one thing, `ValueStorage`: a column of the owner (a property, 037) or a member of the rows of an entity
(the relationship reference that has it). What reads or writes a collection asks the storage whether it accepts writes and
whether its values are read as rows. A table of its own (`table:`) is a third storage, which this specification does not add.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM405 | An item that cannot be read, or that is read wrongly: not a `Map`, `?.` missing, the entity item used as a value |
| ORM406 | `from:` and `value:` that do not say what they have to |
| ORM407 | A `value:` member that cannot be the value |
| ORM408 | A write to a collection that only reads |
| ORM409 | A shape of a collection of values |

## Success Criteria

- Each form returns the same rows on PostgreSQL and SQLite.
- `EXPLAIN` of an item of a `Map` of entities searches the index of the unique set of owner and key.
- The SQL of the queries that existed before is unchanged.
- The generated code stays free of reflection and runtime SQL compilation.

## Out of scope

`table:`, more than one item of a map in one statement, an item of an item, `struct` elements, and access by position.
