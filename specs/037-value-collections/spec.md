# Feature Specification: A Collection Of Values Is A Column Of Its Owner

**Feature Branch**: `037-value-collections`

**Created**: 2026-12-25

**Status**: Draft

**Amends**: [034](../034-collections/spec.md), [031](../031-migration-language/spec.md)

## Context

A `Set`, `List`, `Bag` or `Map` could only hold entities, which have a table of their own. A collection whose element is a
value is now one column of the table of its owner.

```goql
entity Product {
  id: Long @primary;
  tags: Set<String>;
  images: List<String> @column("image_urls");
  titles: Map<String, String>;
}

mutation tag_product(id: Long, tag: String) {
  update Product p where p.id == id set { p.tags += tag }
}
```

| | PostgreSQL | SQLite |
| --- | --- | --- |
| `Set<V>`, `List<V>`, `Bag<V>` | array (`text[]`) | JSON text |
| `Map<K, V>` | `jsonb` | JSON text |

## User Scenarios & Testing

Each on PostgreSQL and SQLite.

### User Story 1 - Values are a column (Priority: P1)

1. **Given** `tags: Set<String>`, **Then** the table has one column, `NOT NULL`, with an empty collection as its default.
2. **Given** a row, **Then** `select p`, `select p { id, tags }`, `select { t = p.tags }`, `into`, `let`, `returning`, a shape
   under a to-one and a shape inside a collection of entities give it back, with 0, 1 and 3 items.
3. **Given** an element type that is not accepted, a scalar with constraints, an annotation that speaks of one value, `?`, or a
   collection option, **Then** the build fails and says why.

### User Story 2 - One statement changes one collection (Priority: P1)

1. **Given** `insert` or `update` with a parameter of the collection type, **Then** the whole collection is written.
2. **Given** `+=`, `-=`, `p.titles[key] = value` and `p.titles -= key`, **Then** the change is made by one statement.
3. **Given** two connections that change one row at once, **Then** neither loses the items of the other.

### User Story 3 - Searching (Priority: P1)

1. **Given** `p.tags.Contains(x)` or `x in p.tags`, `p.titles.ContainsKey(k)` and `p.tags.Count()`, **Then** the database answers.
2. **Given** `==` between collections, `order by` one, or one as a key, **Then** the build fails.

## Requirements

### Declaration

- **FR-001**: The element of a `Set`, `List` or `Bag`, and the value of a `Map`, MAY be `String`, `Char`, `Byte`, `Short`, `Int`,
  `Long`, `Decimal`, `Bool`, `Uuid`, `DateTime`, `LocalDateTime`, `Date` or `Time`, or a scalar without constraints or an
  alias
  that stands for one of them. An alias of a whole collection (035) works as written out.
- **FR-002**: The key of a `Map` MAY be any of these but `Decimal`: `1.5` and `1.50` are one key in C# and two in JSON.
- **FR-003**: `Float` and `Double` are refused: SQLite holds a collection as JSON, which has no NaN and no infinity. `Json` and
  `JsonText` are refused. Each is `ORM330`, which lists the accepted types. A name that starts in lowercase is a mistyped value
  type (`ORM003`), as in a member of one value: entities are PascalCase.
- **FR-004**: A scalar with constraints as element, key or value is `ORM331`: neither database checks the items of a column.
- **FR-005**: A value collection MUST NOT have `@primary`, `@unique`, `@concurrency`, `@generated`, `@default` or a constraint
  annotation, and no constraint of its entity names it (`ORM332`). `@column` works.
- **FR-006**: An element or a collection with `?` is `ORM333`.
- **FR-006a**: A refused collection is told once, at the type that is wrong (the key of a `Map` apart from its value): its entity
  lacks a member, so the units that use it say nothing. A parameter of a refused type is left out of its unit in the same way.
- **FR-007**: `key:`, `order:`, `index:` and `owner:` are `ORM300`: they say nothing about values, and a collection of values takes
  no option. A `List` needs neither `order:` nor `index:`; its order is that of the array.
- **FR-008**: `table:` and `from:` on a value collection, a `struct` declaration, and reading one item (`p.titles[locale]`) do not
  exist yet (`ORM140`, not supported yet).
- **FR-009**: The column is `NOT NULL` with the empty collection as its database default (`'{}'` in the schema snapshot,
  which SQLite writes as `'[]'` for a `Set`, `List` or `Bag`), so that adding the member to a table
  with rows needs no value. An insert that leaves the member out writes an empty one.

### C#

- **FR-010**: The member of the entity and of every shape is `IReadOnlySet<V>`, `IReadOnlyList<V>` (`List` and `Bag`) or
  `IReadOnlyDictionary<K, V>`.
- **FR-010a**: The order of the entries of a `Map` is not kept: PostgreSQL orders them its own way, SQLite keeps the order of
  insertion. The guide says so.
- **FR-011**: A `Set` of values is a `KeyedSet<V>` over the array that is read, comparing by value, texts by ordinal; the index is
  built at the first search (034 FR-011).
- **FR-012**: A `Time` of a `Set` is kept to the microsecond and once. A `DateTime` is kept to the microsecond, as in a
  column of its own. Two keys of a `Map` parameter that are one value at
  that precision are refused when the parameter is bound; two such elements of a `Set` are written once.
- **FR-013**: A text with `\u0000` is refused by PostgreSQL, as in a column of its own; SQLite keeps it, in an element and in a
  key. A text with an unpaired surrogate MUST NOT be written as another text: both databases
  refuse it.
- **FR-014**: A collection of values inside a collection of entities travels as one JSON text for each element, because PostgreSQL
  has no array of arrays of different lengths.

### Writing

- **FR-015**: `Set<V>`, `List<V>`, `Bag<V>` and `Map<K, V>` are types of a parameter, with the C# types of FR-010 (`List<V>` is the
  list parameter that `in` takes). A parameter is assigned to a member of the same kind, element and key types; they do not
  convert into each other. A parameter of a collection type MUST NOT be `optional`.
- **FR-016**: A whole collection is assigned a parameter and nothing else.
- **FR-017**: `+=` and `-=` take one value of the element type or a parameter of the same collection type (not on a `Map`, whose
  `-=` takes a key). On a `Set`, `+=` adds only what is not there. On a `List` or a `Bag` it appends, and `-=` removes
  every item
  that is equal.
- **FR-018**: `p.titles[key] = value` sets one item and `p.titles -= key` removes one, whether or not the key was there. `key` and
  `value` are parameters or constants.
- **FR-019**: One statement assigns one member once, so it changes one item of a map.
- **FR-020**: Each change is computed by the statement from the stored value, so that two at once keep both (PostgreSQL at its
  default isolation level; SQLite writes one at a time).
- **FR-021**: A version (`@concurrency`) of the owner counts a change as it does any other.

### Searching

- **FR-022**: `p.tags.Contains(x)` and `x in p.tags` mean the same on a `Set`, a `List` and a `Bag`; `not in` is its negation.
  `in` takes no other member: `x in p.name` does not search the text. `p.titles.ContainsKey(k)` asks a `Map`. `Count()` counts the items or the entries, as it does a collection of entities.
- **FR-023**: On PostgreSQL they are `@>` and `?`, which a GIN index serves. SQLite reads the whole column.
- **FR-024**: The key of `ContainsKey` is a parameter or a constant, or a member when the key is a `String`, a `Char` or a whole
  number.
- **FR-025**: `==` and `!=` between collections, `order by` one, `select distinct` of one, and one as a key of a collection or a
  primary key fail the build (`ORM041` or the rule of the place). No other method of a collection of entities exists for
  values.

### Schema

- **FR-026**: `CREATE TABLE`, the schema snapshot, the comparison with an existing database (027), `migration create`, the replay
  and the Goodb Migration Language treat the member as a column. The Goodb Migration Language writes it as the schema does.
- **FR-027**: Turning a member into a collection, or changing its kind or element type, is a change that the tool does not derive.
- **FR-028**: A kept collection keeps its default, so `restore` takes no value for it and `create` writes no `todo`.

## Diagnostics

| Number | Says |
| --- | --- |
| ORM300 | An option on a collection of values that says nothing about values |
| ORM330 | A type that a collection of values cannot hold |
| ORM331 | A scalar with constraints in a collection of values |
| ORM332 | An annotation or a constraint that speaks of one value |
| ORM333 | An optional element or collection of values |
| ORM140 | (existing) What does not exist yet |

## Out of scope

A table of its own for the values (`table:`), values that come from an entity (`from:`), `struct` elements, reading one item,
aggregates and `Any`/`All` over values, more than one item of a map in one statement, and indexes declared in the schema.
