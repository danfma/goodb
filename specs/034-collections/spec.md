# Feature Specification: Collections Are Configured In Parentheses, And A Set Is A Set

**Feature Branch**: `034-collections`

**Created**: 2026-12-25

**Status**: Implemented

**Amends**: [030](../030-collections/spec.md)

## Context

An annotation in front of a member speaks of the table or the column it stands on. `@order_by` and `@key` spoke of the collection,
which has neither. What speaks of a collection now stands in parentheses after its type. A name without quotes there is a member of
the element; quotes are kept for names of the database, which no option takes yet.

```goql
entity Invoice {
  @primary id: Long;
  lines: List<InvoiceLine>(order: [group desc, position]);
  discounts: Map<String, Discount>(key: code);
  notes: Set<Note>;
  marks: Bag<Note>;
}

entity User {
  @primary id: Uuid;
  written: Set<Post>(owner: writer);
  edited: Set<Post>(owner: editor);
}
```

A `Set<T>` was an `IReadOnlyList<T>` in C#. It is now an `IReadOnlySet<T>` that compares its elements by their key.

## User Scenarios & Testing

Each read on PostgreSQL and SQLite.

### User Story 1 - The options stand after the type (Priority: P1)

1. **Given** `order: [group desc, position]`, `order: position` or `key: code`, **Then** the reads are those of 030.
2. **Given** an option that does not exist, stands twice, or does not belong to the kind of collection, **Then** the build fails
   (ORM300) and lists the options that the kind takes. Options on a member that is no collection fail the same way.
3. **Given** `@order_by` or `@key`, **Then** the build fails (ORM105) and shows the whole declaration in the new form, and
   `tooling/convert-annotations` rewrites it, comments and line breaks kept.

### User Story 2 - One of two references owns a collection (Priority: P1)

1. **Given** `owner: writer` and `owner: editor`, **Then** each collection has the elements of its own reference.
2. **Given** `owner:` on a member that is not a reference of the element to the entity, **Then** the build fails (ORM301).
3. **Given** a collection that an abstract entity declares, or an entity that contains itself, **Then** `owner:` works the same.

### User Story 3 - A set is a set (Priority: P1)

1. **Given** a `Set` in a shape, **Then** the result is an `IReadOnlySet<T>` whose `Contains`, `SetEquals` and the rest compare
   elements by their key and by nothing else: two notes with one text are two elements.
2. **Given** a shape of a `Set` that leaves out a member of the key, **Then** the build fails (ORM303) and says to select it or to
   declare the collection a `Bag`.
3. **Given** an element without a primary key, in a `Set` without `key:`, **Then** the build fails (ORM302).

### User Story 4 - One member instead of an object (Priority: P2)

1. **Given** `select p { id, titles: text }`, **Then** a `Map` gives `IReadOnlyDictionary<K, String>`, and a `List` or a `Bag` an
   `IReadOnlyList<String>`, without a record in between.
2. **Given** a `Set`, **Then** only the member that is its whole key can stand there (`notes: id` is an `IReadOnlySet<Int64>`).

## Requirements

### Options

- **FR-001**: A collection type MAY be followed by `(name: value, …)`. In this version the options are:

  | Option | Value | `Set` | `List` | `Bag` | `Map` |
  | --- | --- | --- | --- | --- | --- |
  | `order` | `member [desc]`, or `[member [desc], …]` | | yes | | |
  | `key` | one member | yes | | | yes |
  | `owner` | one reference of the element | yes | yes | yes | yes |

- **FR-002**: An option that does not exist, stands twice or does not belong to the kind, a value of another form (a quoted name,
  `desc` outside `order`, empty parentheses or brackets), and parentheses after the type of a member that is no collection, fail the
  build (ORM300). The message lists the options of the kind.
- **FR-003**: `@order_by` and `@key` are removed (ORM105). The message shows the declaration to write.
- **FR-004**: The rules of 030 stay, with their numbers: ORM175 to ORM181. Their messages show the new form. ORM036 is no longer
  what says that an option is on the wrong kind of collection.

### Owner

- **FR-005**: `owner:` MUST name a single reference of the element whose target is the entity that has the collection (ORM301). An
  entity that inherits the collection is that entity. Where the element refers to the entity more than once, ORM039 shows `owner:`.

### Set

- **FR-006**: The key of the elements of a `Set` is the primary key of the element, composite ones included, or the member of `key:`.
  The member of `key:` follows the rules of the key of a `Map`, save that there is no `K` for its type to be: required, a value
  member, of a type a primary key accepts, and unique for each owner (ORM178, ORM179, ORM180). `key:` that names the only member of
  the primary key changes nothing.
- **FR-007**: An element without a primary key cannot be in a `Set` without `key:` (ORM302).
- **FR-008**: A shape of a `Set` MUST select every member of the key (ORM303). A member of the key that is a reference is selected by
  a shape of the reference that has the key of its target (`invoice: { id }`); this holds for the reference back to the owner too,
  since the key is the whole primary key. A member selected under another name counts, where the language can rename one; on the
  `main` this branch starts from, a shape cannot.
- **FR-009**: In a result a `Set` is an `IReadOnlySet<T>`, of the type `Goodb.Abstractions.Querying.KeyedSet<T>`: sealed, read-only,
  over the array that is read. It enumerates in the order of the array, which is not specified.
- **FR-010**: All members of `IReadOnlySet<T>` follow the comparison by key, with any `IEnumerable<T>` as argument.
- **FR-011**: The index of hashes is built at the first search, not at the read. A set of 8 elements or fewer is searched by
  `Contains` without one. Reads from several threads at once are safe.
- **FR-012**: The comparer is generated, without reflection, boxing or an allocation for each comparison. Texts compare by ordinal.
- **FR-013**: Two rows with one key can only come from a database without the uniqueness (027). Both are enumerated and counted in
  `Count`. The set operations see one key, as a `HashSet<T>` of those elements would.
- **FR-014**: The columns of the statement and the transport of 018 do not change.

### One member

- **FR-015**: In a shape, `collection: member` selects one value member of the element, and `collection: reference.id` the id of a
  single reference of the element, where `id` is the primary key of the target. Anything else (an object, a collection, a longer
  path, a member of a to-one reference) fails the build (ORM304, or ORM011 for a member that does not exist).
- **FR-016**: The result is a collection of the values, of the kind of the collection. An optional member, and the id of an optional
  reference, give optional values.
- **FR-017**: A `Set` takes only the member that is its whole key (ORM304).

## Diagnostics

| Number | Says |
| --- | --- |
| ORM105 | `@order_by` or `@key` was removed, with the declaration to write |
| ORM300 | An option that the collection does not take, or a value an option does not take |
| ORM301 | `owner:` names no reference of the element back to the entity |
| ORM302 | A `Set` of an element without a key |
| ORM303 | A shape of a `Set` that leaves out a member of its key |
| ORM304 | A member that cannot stand alone for the elements of a collection |

## Compatibility

Nothing was published, so there is no transition. `@order_by` and `@key` become options. The type of a `Set` in a result changes from
`IReadOnlyList<T>` to `IReadOnlySet<T>`: code that indexes it declares the collection a `Bag`. A shape of a `Set` that left out the
key no longer builds. Nothing of this is in the database, so the migrations and the schema snapshot do not change.

`System.Text.Json` writes a set as an array.

## Out of scope

- The options `index`, `start`, `table`, `schema`, `from`, `value` and `inverse`: they are unknown options until a specification
  gives them a meaning.
- Options in the declaration of an alias of a collection: `ORM300` sends them to the member that uses it.
- One member of a to-one reference.
