# Feature 045 — Types of the user in C#

A `scalar` may name a C# type of the user, and the generated code then has that type where it had the type of the base.
The database does not change.

```goodbql
scalar Email extending String @csharp("Domain.Email", converter: "App.EmailConverter");
scalar Code extending String @max_length(3) @csharp("App.Code");   # the type is its own converter
```

```csharp
namespace Goodb.Abstractions.Mapping;

public interface IDatabaseConverter<TValue, TDatabase>
{
    static abstract TValue FromDatabase(TDatabase value);
    static abstract TDatabase ToDatabase(TValue value);
}
```

## Requirements

- **FR-001** `@csharp("Type")` and `@csharp("Type", converter: "Converter")` go on a `scalar` and nowhere else, and take
  no database. Without `converter:`, the converter is the type.
- **FR-002** The names are qualified C# names, written as `into` writes them, without `global::`, type arguments or `?`.
  A part that is no identifier, or is a reserved word of C#, is `ORM395`.
- **FR-003** `TDatabase` is the C# type of the base of the scalar. For a `LocalDateTime` it is `System.DateTime`.
- **FR-004** The generator looks no type up. It calls `global::Converter.FromDatabase` and `ToDatabase` directly, and
  writes, once for each conversion, a use of a method constrained to
  `IDatabaseConverter<TValue, TDatabase>`, so that the compiler demands the interface (`CS0311`). No reflection, boxing
  or virtual call. The converter class itself may be `public`, or `internal` in the same assembly under either
  `GoodbAccessibility`; the two methods are public members of it, which the generated code calls by name, and not explicit
  implementations of the interface.
- **FR-005** Members of the scalar have the type of the user in entities, keys, foreign keys, the key type of a composite
  key, results, shapes, keys of maps and elements of sets of entities, `into`, `returning`, `with` bindings, and the
  value of `Min` and `Max`. An optional one is `T?`, for a class and for a struct. Null never reaches the converter. What a
  `with` binding holds is null only where the member that it returns is optional: its statement returns a row, or fails.
- **FR-006** A parameter is declared with the name of the scalar (or an alias of it): `email: Email`,
  `email: optional Email`, `ids: List<Email>`. It then has the type of the user, and what it binds is converted. A scalar
  without `@csharp` is a parameter type too, of the C# type of its base; a parameter checks no constraint of it. Where the
  files of a module declare such a scalar over two bases, it is no parameter type; a session value of it
  has the base of the first file by its path. `Set`, `Bag` and `Map` parameters take no scalar, as before. A parameter declared with the base stays of the base and binds as it did.
- **FR-006a** A scalar with the name of a type of the language or of an entity of its module is `ORM323`, and the name keeps
  meaning the other thing in the units: as a parameter type it would be read as the base of the scalar where a member of another file is
  of the type of the language. One whose base is refused is told where it is declared, and gives up the units that use it.
- **FR-007** A list of a type of the user holds no null: one is refused when the statement is bound, and in a mutation with a
  `with` before the first statement runs.
- **FR-008** `??`, a conditional and a `let` keep the type of the user when every value they choose from is of that one
  type or a literal, and the result is of the base of that type. A result of a wider type, as `level ?? 3000000000` of a
  scalar over `Int`, has that type, since the converter does not take all its values. Anything computed (arithmetic,
  concatenation, a text function, `Sum`, `Average`, the call of a function) has the type of the base.
- **FR-009** Nothing changes in the database: columns, DDL, migrations, comparisons, ordering, checks, defaults, and the
  literals of a unit are those of the base.
- **FR-010** What `FromDatabase` or `ToDatabase` throws reaches the caller as it is. Both are pure: the same input gives
  the same output, with no other effect. One value may be converted more than once, as where the kind of a date is checked,
  or a shared part compared (040), before it is bound.
- **FR-011** A session value (041) declared with the scalar, or an alias of it, has the type of the user in the record of
  its module and where a unit selects it. The setting of the database, `@default` and policies have what `ToDatabase` gives.
- **FR-012** An item of a `Map` of entities (047) has the types of its members: whole, by a member and as a shape. A
  collection of values that is read from an entity (`from:`) is of the base that it is declared with, whatever scalar the
  member of `value:` or `key:` has; declared with the scalar, it is `ORM396`.
- **FR-013** `@csharp` and `@postgres::column_type` (044) go on one scalar: the converter gives the value of the base,
  and the SQL casts it.
- **FR-014** A key of a type of the user over `Short`, `Int` or `Long` may be `@generated`: the column is the identity of
  the base, and the database fills it. An insert without `returning` gives the row, `returning` the key, and a `with`
  binding holds it; `overwrite`, `on conflict` and `GetAsync` take it. Over `String` or `Uuid` it is `ORM155`.
- **FR-015** A reference to an entity with a key of one member is compared, by `==` and `!=`, with a parameter or a `with`
  binding of the base of that key, as the foreign key of the row, without a join; also where the reference is a part of a
  composite reference, on the column that it shares with a member of the row (040) if it does. A reference that is itself
  declared with members to share is refused as before. A literal, another reference, ordering and `in` are `ORM065`, as before.
  The reference of an item of a `Map` (047) is compared through a `let` that names the item (`d?.owner == owner`), not
  straight off `map[key]?`, which reads values alone. A session value is no value of a caller: a policy compares it with a
  reference, and a unit names the member.

## What is refused

| Number   | What                                                                                                 |
|----------|------------------------------------------------------------------------------------------------------|
| `ORM395` | A name of `@csharp` that is no qualified C# name.                                                     |
| `ORM396` | A collection of values (member or parameter) whose element or key is a scalar with `@csharp`.         |
| `ORM397` | A scalar declared by several files of a module, which do not agree on its base, C# type or converter. |
| `ORM398` | A parameter of a scalar of an integer with `@csharp` after `skip` or `take`.                          |

`ORM399` is not used. A member that shares a column of a reference (040) has to be of the same C# type and converter
as the part that it holds, which the diagnostics of shared parts say.

## Decisions

- A collection of values is refused (`ORM396`) and not converted: each of its operations is one statement over the stored
  value, and each would need the conversion of every element and key of its own.
- The interface is in `Goodb.Abstractions.Mapping`, the namespace of the other types about mapping.
- The check of types of the units stays that of the base. GoodbQL does not tell two scalars of one base apart.
- The generated result records are `partial`, as the entities are.
- FR-015 changes a rule of 040, which refused a reference to a key of one member wherever it stood for its value.
- A generated `Uuid` is not designed here.

## Out of scope

- The language server does not read C#: it says nothing of a type that is not there.
- A converter of a whole entity, or of a type without a scalar.
