# Feature Specification: `alias` and `trait`

**Feature Branch**: `035-alias-and-trait`

**Created**: 2026-12-25

**Status**: Implemented

**Input**: "A name for a type, and members that entities reuse without being a kind of one another."

## Context

A schema repeats long types, and the only way to share members between entities is `abstract entity`, which says that an
entity *is* one. Two words are added:

| | What it is | Has rules | |
| --- | --- | --- | --- |
| `alias` (new) | another name for a type, a collection included | no | `alias Titles = Map<String, Title>;` |
| `scalar` | a value with constraints | yes | `scalar Locale extending String @max_length(5);` |
| `trait` (new) | members that entities reuse | those of the members | `trait Audited { created_at: DateTime; }` |
| `abstract entity` | an entity that others inherit from, a table for each concrete entity | those of the members | `abstract entity Party { … }` |

```goql
alias Money = Decimal;
trait Audited { created_at: DateTime; updated_at: DateTime?; }
abstract entity Party { id: Uuid @primary; name: String; }
entity Person extending Party, Audited { birth: Date; }
```

## Requirements

### `alias Name = Type;`

- **FR-001**: An alias names a value type, a `scalar`, an entity, a collection with its type arguments
  (`Set<T>`, `List<T>`, `Bag<T>`, `Map<K, V>`) or another alias. It is gone after the parser: the generated C#, the SQL,
  the schema snapshot and the migrations are those of the type that it names, byte for byte. The one exception is by
  design: the snapshot also carries the text of each `.goql` file as written (031), to be read again with the parser of
  the build, so that text holds the `alias` lines. Its tables hold nothing of them.
- **FR-002**: An alias takes no annotation (`ORM036`; the message says that a type with rules is a `scalar`).
- **FR-003**: An alias is not optional: `alias A = String?;` and `alias A = List<B?>;` are `ORM322`. The `?` stands where
  the member is declared. A member of a collection alias takes no `?`, as a member of the collection does not.
- **FR-004**: An alias is used wherever its type can be: the type of a member, the type arguments of a collection, the base
  of a `scalar`, `extending` (for an abstract entity), the type of a parameter of a unit, and the entity of a unit
  (`from u in A`, `insert A u`). It may be declared after its use, in any file of its module. The alias tables are per
  module: an alias does not reach another one.
- **FR-005**: An alias of itself, directly or through others, is one `ORM321`, at one of its declarations, that names the
  cycle.
- **FR-006**: A name that an entity, a `scalar`, a `trait`, another alias of the module or a type of the language has is
  `ORM323`; the alias is then ignored, so the name keeps meaning the other thing.
- **FR-007**: An alias of a type that does not exist in the module is one `ORM320`, where the alias is. What uses a broken
  alias says nothing more. An alias that has a name and is not finished is broken in the same way, after its `ORM001`.
- **FR-008**: A message about a member whose type is an alias names the alias.

A file still reaches, through an alias, only what it reaches without one: an alias of a `scalar` or of an entity that the
file does not declare means what that name means there.

### `trait Name { members }`

- **FR-009**: A trait has no table, is not queried, is no type of a member (and so no target of a reference or of a
  collection) and cannot be named by an alias: each is `ORM324`, which says what a trait is. Reusing the name of another
  declaration is `ORM323`. What extends a trait that is refused lacks its members and says nothing more; the removed
  forms (`ORM105`) written inside of it are still reported.
- **FR-010**: Its members are those an `abstract entity` takes: values, references, collections and computed ones, with
  their annotations. `@unique(…)`, `@primary(…)` and `@check(…)` about several members stand before the trait. `@table` is
  `ORM036`. `@primary` on a member of a trait makes it the key of each entity that takes it; the trait itself is never
  referred to.
- **FR-011**: An entity, an `abstract entity` and a `trait` take any number of traits in `extending`, mixed with abstract
  entities. A trait that extends anything but a trait is `ORM034`.
- **FR-012**: As with an abstract entity, a trait is declared before what extends it, in the same file; files that use it
  declare it each.
- **FR-013**: A trait reached by two ways counts once: its members and constraints. Two members with one name from two
  places are `ORM034`, as between two abstract entities. An abstract entity reached by two ways stays the error it is.
- **FR-014**: The order of the columns is that of the abstract entities: what each name in `extending` brings, in the order
  written (each with what it extends first), then the members of the declaration itself. All value columns come first, in
  that order, then the columns of the references, in that order. A trait reached twice stands where it is first.
- **FR-015**: No C# interface and no type is generated for a trait.
- **FR-016**: Nothing changes for `abstract entity`: extending several stays accepted, and `from p in Party` stays the
  error that it is. A schema with one gives what it gave, byte for byte.

`alias` and `trait` begin a declaration only there: a member, a parameter, a unit or an alias of a query with one of these
names stays valid. The Goodb Migration Language (031) names neither: the lowering gives it the flattened entity.

## Diagnostics

| Number | Meaning |
| --- | --- |
| `ORM320` | Alias of a type that does not exist |
| `ORM321` | Alias of itself |
| `ORM322` | Optional type in an alias |
| `ORM323` | Name of an alias, a scalar (045) or a trait that something else has, or of an entity named as a value type |
| `ORM324` | Trait used as a type |

While a file uses a broken alias, the rules that need the whole of its entities are not run over it, since what they
would find follows from the alias. The same holds
for a file that extends a refused trait. `ORM325` to `ORM329` are not used. `ORM034` (inheritance) and `ORM036` (annotation or target) are reused where the rule is
that of the abstract entities.

## Out of scope

- Reading an abstract entity (`from p in Party`) and other ways to lay out its tables: a specification of their own.
- A C# interface for a trait.
- Options in the declaration of an alias (`alias Lines = List<Line>(order: position);`): they are refused (`ORM300`), and go
  on the member that uses it (`lines: Lines(order: position);`).
