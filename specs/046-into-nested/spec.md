# Feature Specification: `into` For Objects With Children

**Feature Branch**: `046-into-nested`

**Created**: 2026-12-26

**Status**: Draft

**Amends**: [009](../009-shape-selection/spec.md), [034](../034-collections/spec.md)

## Context

`into` builds a type of the user from a composition only. A shape, which is how an object with its children is read, always
gives generated records. Now the root of a shape, and each nested object, to-one or to-many, may name the type that it builds.

```goql
query order(id: Uuid) {
  from o in Order
  where o.id == id
  select o {
    id,
    customer: { id, name } into Domain.Customer,
    items: { id, quantity } into Domain.OrderItem
  } into Domain.Order
}
```

```csharp
public sealed record Customer(Guid Id, string Name);

public sealed record OrderItem(Guid Id, int Quantity);

public sealed record Order(Guid Id, Customer Customer, IReadOnlySet<OrderItem> Items);
```

`into` is written after what it builds, as it already is after a composition. No new word, clause or declaration is added.

## Requirements

### Where `into` is written

| Written after | Builds |
| --- | --- |
| the shape of the query, `select o { … }` | the result |
| the shape of a reference, `customer: { … }` | the object of the reference |
| the shape of a collection, `items: { … }` | each element of the collection |
| the shape or composition of a query in parentheses, `(from … select i { … } into T)` | each element of that member |
| the composition of the query, `select { … }` | the result, as before |

- **FR-001**: Each `into` is its own: one on a nested object demands none on the root or on another node, and the reverse. A
  node without `into` keeps its generated record, under the same name as before. A generated record holds a member of a type
  of the user by that type.
- **FR-002**: The generated code calls the constructor with named arguments, the name of each member of the node in
  PascalCase. Goodb looks up no type and asks for no interface or attribute: what does not fit is a C# error on the generated
  call, as with a composition.
- **FR-003**: A type name is written as after a composition: `global::` is put before it, so it is written with its
  namespace.
- **FR-004**: An optional reference without a row gives `null`, so the parameter it fills has to take it.
- **FR-005**: A collection keeps the kind that it was declared with (`IReadOnlySet`, `IReadOnlyList`, `IReadOnlyDictionary`)
  over the type of the user.
- **FR-006**: The SQL, the statement count and the round trips are those of the same query without `into`.
- **FR-007**: What a query without `into` generates is unchanged, byte for byte.

### The key of a `Set`

- **FR-010**: A shape of a `Set` still selects the key of its elements (`ORM303`), with or without `into`.
- **FR-011**: The type of the user says the key by having it: the set compares the elements by the properties that are named as
  the members of the key, in PascalCase (`Id`; for a key with a reference, `Owner.Id`). Nothing is declared. A type without the
  property is a C# error in the generated comparer (`CS1061`). Its own `Equals` is not used by the set.
- **FR-012**: The type may be a class, a record or a struct.

### Groups and `returning`

- **FR-020**: A query of a group takes `into` as any query does.
- **FR-021**: `returning` takes an entity, members or one member, and no shape and no composition today; it takes no `into`.

### Errors

| Code | When |
| --- | --- |
| `ORM059` | `into` follows a `select` that builds no object out of named members: an entity, a list of members (`{ a.x, a.y }`) or a value, of a query or of a query in parentheses. |
| `ORM400` | `into` follows one member of a collection (`titles: text into T`), whose elements are values. |
| `ORM401` | `into` is written in a query in parentheses whose rows are no member of the result: the source of an aggregate or of `Contains`, or a `let` that no member reads. |

`ORM402` to `ORM404` are not used.

### A member called `into`

`into` right after the `}` of a nested shape, followed by a name, names the type. Before, with commas left out, the same text
selected a member called `into` and another one. Write the comma, as in `writer: { name }, into`, to select such a member.

## Success Criteria

- On PostgreSQL and SQLite, a query gives the same values into types of the user as into generated records, for a required and
  an optional reference, for a `Set`, a `List`, a `Bag` and a `Map`, and for a query in parentheses.
- A project that does not reference Goodb declares the types and a project that does fills them.
- The same runs when published with Native AOT, with no warning.
