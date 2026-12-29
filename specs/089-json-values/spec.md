# Feature Specification: Read a value inside a `Json`

**Feature Branch**: `fix/issue-25`

**Created**: 2026-12-29

**Status**: Approved syntax

## Context

Goodb stores `Json` documents as `jsonb` on PostgreSQL and `TEXT` on SQLite (020). Previously a query or mutation could only read or compare the whole document as a string, without projecting, filtering, joining, or assigning typed values stored inside it.

```goql
query orders_of(city: String) {
  from e in Event
  where e.payload["customer"]["city"] as String == city
  select e { id, total = e.payload["total"] as Decimal }
}
```

A value inside a `Json` is read by one or more string-literal keys followed by `as <Type>`. The result is always optional (`Type?`): any missing key, non-object intermediate value, JSON `null`, SQL `NULL`, type mismatch, or numeric value that the requested type does not hold produces `null` rather than failing the query.

## Requirements

### Syntax and typing

- **FR-001**: Reading a value inside a `Json` has the form `expr["key"]…["key"] as Type`, where:
  - `expr` has type `Json` (including `Json?`, a `scalar` extending `Json`, an `alias` of `Json`, a member accessed through a to-one reference or `?.`, a `let` binding, or a record member).
  - Each key in brackets is a string literal (`"..."`). Array positions (`[0]`), parameters (`[key]`), members (`[e.key]`), and computed expressions (`["a" + "b"]`) are refused (`ORM672`).
  - `as Type` is required. Reading a `Json` by key without `as Type` is refused (`ORM670`), telling the author to write `as <Type>`.
  - `as` is contextual and remains free as a name everywhere else. It binds tighter than unary and binary operators and looser than `["key"]` chaining; calling methods or properties on the result uses parentheses, e.g. `(e.payload["name"] as String).ToLower()`.
- **FR-002**: The result is always optional (`Type?`), even when the `Json` column itself is required. It participates in comparisons, `is null` / `is not null`, `??`, `?:`, `in`, `like`, arithmetic, `order by`, `distinct`, `join … on`, `let`, `select`, `select … into` (requiring an optional target member unless coalesced), and mutation assignments (requiring an optional column unless coalesced).
- **FR-003**: Supported target types in this version are:
  `String`, `Bool`, `Byte`, `Short`, `Int`, `Long`, `Float`, `Double`, `Decimal`.
  Any other type (including `Uuid`, `DateTime`, `LocalDateTime`, `Date`, `Time`, `Bytes`, `Char`, `Json`, `JsonText`, custom scalars, entities, or unknown names) is refused (`ORM671`), naming the nine supported types.
- **FR-004**: Writing `as Type` on an expression that is not a keyed `Json` (such as `e.payload as String` without a key, `e.map["k"] as String` over a `Map`, `e.title["k"] as String`, or `e.count as Decimal`) is refused (`ORM675`).
- **FR-005**: Writing a key inside a `Json` (`e.payload["k"] = v`) is not supported in this version and is refused (`ORM676`), advising to assign the whole `Json` member instead.

### Allowed and forbidden places

- **FR-006**: Reading a `Json` value is allowed in queries (`where`, `let`, `join … on`, `order by`, `select`, subqueries) and in the `where` and assigned values of mutations (`insert`, `update`, `delete`, `matched by … else update if`).
- **FR-007**: Reading a `Json` value is refused (`ORM674`) in:
  - `check` (`check`, `postgres::check`, `sqlite::check`, member `@check`)
  - `postgres::policy`
  - `index` and `unique` (`where:` conditions and key expressions)
  - `@default`
  - migrations (`.goml` definitions and data statements; data statements wrap the error in `ORM239` with the refusal message)
- **FR-008**: Reading a key from `JsonText` (with or without `as Type`) is refused (`ORM673`), telling the author to use `Json`.

### Runtime semantics and cross-database parity

- **FR-009**: The expression returns `null` when:
  - the `Json` column or expression is SQL `NULL`;
  - any key on the path is missing;
  - the document or any intermediate value on the path is not a JSON object (including arrays: `["0"]` is always an object key, never an array index);
  - the reached value is JSON `null`;
  - the reached value is of another JSON type (no coercion: `"12"` as `Int` is `null`, `12` as `String` is `null`, `true` as `Int`/`Decimal`/`Double` is `null`, `1` as `Bool` is `null`, `{}`/`[]` as any type is `null`);
  - the reached JSON number does not fit the target type:
    - for `Byte` (`0..255`), `Short` (`-32768..32767`), `Int` (`-2147483648..2147483647`), `Long` (`-9223372036854775808..9223372036854775807`): must be mathematically integral (`1`, `1.0`, `1e2`, `1.5e1`, `-0.0` are integral; `1.5` is not) and within range;
    - for `Float` and `Double`: must be within the finite IEEE 754 range without overflowing to infinity or underflowing a non-zero number to zero (`0`, `-0`, `0.0`, `0e1000` return `0`; `float.MaxValue`/`float.Epsilon` and `double.MaxValue`/`double.Epsilon` round-trip; `1e39`/`1e-50` as `Float` and `1e309`/`1e-400` as `Double` return `null`);
    - for `Decimal`: must fit in C# `decimal` without rounding or overflow (after trimming trailing fractional zeros, scale `0..28` and unscaled magnitude `<= 79228162514264337593543950335`; numbers out of range such as `1e30` or exceeding 28 fractional digits / 96-bit mantissa such as `1e-29` or 35 significant digits return `null`).
- **FR-010**: The database MUST NEVER fail because of the contents of a JSON document.
  - On PostgreSQL, `jsonb_typeof` and numeric range/integrality/precision tests MUST be ordered using nested `CASE` expressions (never `AND` across a guard and a throwing cast) so no cast can be evaluated on an incompatible or out-of-range value.
  - On PostgreSQL, object traversal uses `-> 'key'` (`jsonb -> text`), never `#>` or `jsonb_extract_path` (which index arrays on numeric keys).
  - On SQLite, registered deterministic provider functions (`goodb_json_<type>`) parse the stored UTF-8 JSON directly without going through IEEE 754 `json_extract`, return `NULL` on malformed JSON, resolve duplicate object keys by taking the last occurrence (matching PostgreSQL `jsonb`), handle arbitrary keys (quotes, dots, `$`, brackets, backslashes, line breaks, empty keys, non-ASCII, numeric keys), and perform exact numeric checks matching PostgreSQL.
- **FR-011**: PostgreSQL and SQLite MUST produce the same results for the same table of documents across all nine types and all edge cases listed above.

### Out of scope (not in this version)

- Array indexing (`[0]`)
- Dynamic keys from parameters or members (`[key]`)
- `Uuid`, `DateTime`, `LocalDateTime`, `Date`, `Time`, `Bytes`, `Char`
- Reading a nested document (`as Json`)
- Writing inside a document (`e.payload["k"] = v`)
- Expression indexes over a JSON value (`index(payload["k"] as String)`)

### Tooling and documentation

- **FR-012**:
  - Both Tree-sitter grammars (`goodbql`, `goml`) and both TextMate grammars (`goodbql`, `goml`) recognize and highlight `expr["key"] as Type` (without committing Zed extension grammar pin/version bumps).
  - Completion offers `as` after `expr["key"]` (and chained keys) when `expr` is `Json` (including through a reference or `let`), and does not offer `as` after a `Map` item.
  - Completion offers the exact nine supported types after `as`.
  - Hover shows the JSON read rule and optional type `Type?` on `as`, and shows `Type?` on `let` bindings derived from a JSON read (projected result members retain `ResultMember` hover).
  - Documentation updated: `docs/guides/types-and-constraints.md` (including what is not in this version), `llms.txt`, `tooling/RELEASES.md`, and proved diagnostic example pages `docs/diagnostics/examples/ORM670.md` through `ORM676.md`.

## Diagnostics

| Code | Severity | Meaning |
| --- | --- | --- |
| `ORM670` | Error | Reading a `Json` by key without `as <Type>` |
| `ORM671` | Error | Unsupported target type in `as <Type>` (names the nine supported types) |
| `ORM672` | Error | Non-text-literal key when reading a `Json` (array positions and dynamic keys) |
| `ORM673` | Error | Reading a key from `JsonText` (advises using `Json`) |
| `ORM674` | Error | Reading a `Json` value in a forbidden place (`@check`, policy, index, `@default`, migration) |
| `ORM675` | Error | `as <Type>` used on something other than a keyed `Json` expression |
| `ORM676` | Error | Writing a key inside a `Json` document |

## Open decisions

- **High-precision `Decimal` numbers within range (e.g. `1e-29` or 35 significant digits)**: conservative reading taken — return `null` when the number cannot be represented in C# `decimal` without rounding, matching Rule 4 ("A number that the type does not hold is `null`") and Feature 079's rule against silently rounding decimals.
- **Receiver scope**: any `Json` expression (`Operand.Type == GoodbType.Json`) — entity member, reference path, `let`, record item, or `Json` parameter — is accepted consistently on both databases, while optional `Json?` parameters follow Feature 052's missing-parameter rule.
