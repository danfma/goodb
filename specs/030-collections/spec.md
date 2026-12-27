# Feature Specification: List, Map And Bag Mean What They Say

**Feature Branch**: `030-collections`

**Created**: 2026-12-25

**Status**: Implemented

**Amended by**: [034](../034-collections/spec.md), which replaces `@order_by` and `@key` with `order:` and `key:` after the type, and makes a `Set` an `IReadOnlySet<T>` over the key of its elements (FR-010, FR-011 and FR-014 no longer hold).

**Input**: "`Set`, `List`, `Bag` and `Map` are accepted and all behave as `Set`: a `List` promises an order that nobody keeps, and the
key of a `Map` is ignored in silence. Make them work."

## Context

A to-many member is the other side of a reference (018). This specification gives `List<T>` an order and `Map<K, V>` a key. Both are
facts of the schema that the generated reads use; nothing of them is in the database, so the migrations and the schema snapshot do
not change.

```goql
entity Invoice {
  @primary id: Long;
  @order_by(position)
  lines: List<InvoiceLine>;
  @key(code)
  discounts: Map<String, Discount>;
  notes: Set<Note>;
}

@unique(invoice, code)
entity Discount { @primary id: Long; invoice: Invoice; code: String; amount: Decimal; }
```

## User Scenarios & Testing

Each on PostgreSQL and SQLite, with rows inserted in shuffled order.

### User Story 1 - A list comes back in its order (Priority: P1)

1. **Given** `@order_by(position)`, **Then** a shape returns the elements by `position`, and every member of an element is its own.
2. **Given** `@order_by(group desc, position)`, **Then** `group` goes down and `position` goes up inside it.
3. **Given** two elements with the same values of the members, **Then** they are ordered by the key of the element.
4. **Given** a shape that leaves out the members that order, **Then** the order is the same, and the result does not have them.
5. **Given** a page of parents (`take`, `skip`), **Then** every parent of the page has all its elements, in order.

### User Story 2 - A map is looked up by its key (Priority: P1)

1. **Given** `@key(code)`, **Then** the result is an `IReadOnlyDictionary<String, …>` with one entry per element, under its `code`.
2. **Given** a shape that leaves out `code`, **Then** the keys are the codes, and the element does not have a `code` member.
3. **Given** a parent without elements, **Then** the dictionary is empty, not null.

## Requirements

### List

- **FR-001**: `List<T>` MUST have `@order_by(member, …)`: one or more members of the element, each optionally followed by `desc`.
  Without it the build fails (ORM175), and the message shows how to write it and says that a `Set` has no order.
- **FR-002**: Each member MUST be a value member of the element whose type has an order here: any but `Bool`, `Json` and `JsonText`.
  A member named twice, a member the element does not have, a reference, or a type without an order fails the build (ORM176).
- **FR-003**: The members of the key of the element that are not already named MUST be added at the end, ascending, so that the order
  never depends on the plan of the database. An element without a primary key therefore cannot be in a `List` (ORM181).
- **FR-004**: Values order as in a query's `order by` (016): a missing value first when ascending and last when descending, texts by
  the collation of the database, `Decimal` by number.

### Map

- **FR-005**: `Map<K, V>` MUST have `@key(member)`: one member of the element (ORM177).
- **FR-006**: The member MUST be a required value member of the element whose type is `K`; a custom scalar counts as its base (ORM178).
- **FR-007**: `K` MUST be a type that a primary key accepts: any value type but `Json` and `JsonText` (ORM180).
- **FR-008**: One reference must not have two elements under one key: some primary key or `@unique` of the element MUST be made of the
  member, the reference back to the owner, or both (ORM179), counted in columns: one that a composite reference shares is
  among those of the reference (040). The message shows the `@unique` to add.
- **FR-009**: In a result a `Map` is an `IReadOnlyDictionary<K, …>`. Its keys are compared as .NET compares values of `K` (texts by
  ordinal). Its enumeration order is not specified.

### Bag

- **FR-010**: Through a reference a row cannot be twice in a collection, so in this version `Bag<T>` behaves as `Set<T>`.

### All collections

- **FR-011**: `@order_by` on what is not a `List`, and `@key` on what is not a `Map`, fail the build (ORM036).
- **FR-012**: A member that orders or is the key, and that a shape leaves out, MUST be used by the statement and MUST NOT appear in the
  element.
- **FR-013**: All the columns of one collection MUST come in the same order.
- **FR-014**: The statement and the generated code of a `Set` and of a `Bag` MUST be what they were.
- **FR-015**: The result types stay AOT-clean: no reflection, no boxing.

## Where a collection can be

| Place | |
| --- | --- |
| Shape, with some members of the element | `List` ordered, `Map` keyed |
| Shape, collection below a to-one reference | The same |
| Shape with a page (016 FR-021) | The page is chosen first; the order is inside each collection |
| Collection declared by an abstract entity and inherited | The same |
| Entity that contains itself | The same |
| Whole-entity read (`select a`, `returning`) | The entity has no member for a collection, so nothing changes |
| Collection inside a collection | Still a build error (ORM037) |
| Composition (`select { … }`) and `into` records | The language has no way to put a collection there |
| `order by` of its own inside a shape | The language does not have it; when it does, what it says wins over `@order_by` |
| Query in parentheses or aggregate over the collection (026) | Its `order by` goes first, and the order of the list breaks ties (026 FR-027) |

## Implementation

PostgreSQL writes `array_agg(column ORDER BY …)` and SQLite `json_group_array(column ORDER BY …)` (SQLite 3.44 or later; the bundled
library is newer), with the same terms for every column of the collection. The terms end in the key, so the order is total and the
arrays stay aligned. A `Set`, `Bag` or `Map` has no `ORDER BY`. The providers and the transport of 018 do not change.

## Compatibility

A `List<T>` or a `Map<K, V>` that built before now needs `@order_by` or `@key` (and a `@unique`, which the next migration creates).
The result type of a `Map` changes from `IReadOnlyList<…>` to `IReadOnlyDictionary<K, …>`.

A database that was not created from the schema (027) may lack the unique constraint: two rows with one key then make the read
throw `ArgumentException`, rather than lose one.

## Out of scope

- Collections of values, which is what `Bag<T>` is reserved for.
- `order by`, `where` or `take` on a collection in a shape.
- Ordering by a member of a reference (`@order_by(product.name)`) or by the reference itself.
