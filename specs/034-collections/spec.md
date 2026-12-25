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
  | `index` | one member | | yes | | |
  | `start` | a whole constant, beside `index` | | yes | | |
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

### Index (amendment)

`index:` names the member that keeps the position of each element in a `List`.

```goql
entity Invoice {
  @primary id: Long;
  lines: List<InvoiceLine>(index: position);
  notes: List<Note>(index: seq, start: 1);
}
```

A read orders the list by that member, ascending, and then by the primary key of the element. An `insert` of the element that
leaves the member out gets the next position of its owner. Nothing else maintains it.

#### User Story 5 - A list keeps the position of its elements (Priority: P1)

Each on PostgreSQL and SQLite.

1. **Given** `index: position`, **Then** the list is read by `position` and then by the primary key.
2. **Given** inserts that leave `position` out, **Then** each gets the highest position of its owner plus 1, the first `start`,
   in one statement: in an upsert that inserts, in a `with` block, with `returning`, and with an owner that is a parameter,
   an expression or the result of a binding.
3. **Given** an insert that assigns `position`, **Then** that value is written.
4. **Given** an element deleted or moved, **Then** no other element changes.
5. **Given** two transactions that insert at once on PostgreSQL, **Then** both rows are kept; they may have one position, and
   the primary key orders them. With a `@unique` over the owner and the position, the second one is refused.

#### Requirements

- **FR-018**: A `List` has `index:` or `order:`, one of them (ORM310, or ORM175 with neither).
- **FR-019**: The member of `index:` MUST be a value member that the element declares or inherits, required, of type `Short`,
  `Int` or `Long` (a custom scalar over one included), not part of the primary key, and without `@default`, `@generated` or
  `@concurrency` (ORM311). It is never created. Its other annotations (`@column`, constraints, `@unique`) work as on any
  member.
- **FR-020**: `start:` is a whole constant, 0 when not written. A value of another form is ORM300; one that the type of the
  member does not hold, or `start:` without `index:`, is ORM312. Whether it satisfies the constraints of the member is for the
  database to say, as for any value.
- **FR-021**: An `insert` of the element that does not assign the member writes, in the same statement,
  `COALESCE((SELECT max(position) + 1 FROM element WHERE owner = …), start)`. Assigning it needs no `overwrite`. The
  `update` block of an upsert does not write it unless it says so.
- **FR-022**: The owner is the reference of the element that the list uses (`owner:`, or the only one). A list with `index:`
  whose element has no such reference, or more than one, and two lists that fill one member of an element through two
  references or with two starts, fail the build (ORM313): an insert could not tell which value to write. Two lists through one
  reference with one start fill the member alike, and are allowed.
- **FR-023**: For an optional owner, the elements without an owner count as one list: an insert that leaves the reference out
  takes the next position among them, and one whose value may be NULL compares it NULL-safely.
- **FR-024**: A conflict target that includes the member, in an `insert` that leaves it out, fails the build (ORM314): the next
  position is one that no element of the owner has, so the conflict could only happen by chance, with a row of another owner or
  of a concurrent insert, which the `update` would then change.
- **FR-025**: No uniqueness is asked for or created. A gap stays. `update` and `delete` change no other element.
- **FR-026**: Two inserts at once may take one position: on PostgreSQL, at its default isolation level, neither sees the row
  of the other. Both rows are kept, unless a `@unique` over the owner and the position refuses the second. Where it matters,
  the transaction updates or locks the owner before it inserts; elements without an owner (FR-023) have no such row.
- **FR-027**: The highest position plus 1 is computed by the database. Past the largest value of the member, PostgreSQL refuses
  the insert; SQLite holds no column to a range, so a `Short` or an `Int` is stored and fails when it is read, as with other
  computed values, and past the largest `Long` it stores a floating-point number, which is no next position.
- **FR-028**: The language has no access by position (`lines[n]`).

## Diagnostics

| Number | Says |
| --- | --- |
| ORM105 | `@order_by` or `@key` was removed, with the declaration to write |
| ORM300 | An option that the collection does not take, or a value an option does not take |
| ORM301 | `owner:` names no reference of the element back to the entity |
| ORM302 | A `Set` of an element without a key |
| ORM303 | A shape of a `Set` that leaves out a member of its key |
| ORM304 | A member that cannot stand alone for the elements of a collection |
| ORM310 | A `List` with both `index:` and `order:` |
| ORM311 | A member that cannot keep the position |
| ORM312 | A `start:` that the member cannot hold, or without `index:` |
| ORM313 | A position that an insert could not compute |
| ORM314 | A conflict target with a position that the insert leaves out |

## Compatibility

Nothing was published, so there is no transition. `@order_by` and `@key` become options. The type of a `Set` in a result changes from
`IReadOnlyList<T>` to `IReadOnlySet<T>`: code that indexes it declares the collection a `Bag`. A shape of a `Set` that left out the
key no longer builds. Nothing of this is in the database, so the migrations and the schema snapshot do not change.

`System.Text.Json` writes a set as an array.

## Out of scope

- The options `table`, `schema`, `from`, `value` and `inverse`: they are unknown options until a specification
  gives them a meaning.
- Options in the declaration of an alias of a collection: `ORM300` sends them to the member that uses it.
- Moving elements, keeping positions without gaps, and access by position.
- One member of a to-one reference.
