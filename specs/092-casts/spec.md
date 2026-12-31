# Feature Specification: Say another type for a value

**Feature Branch**: `feat/issue-149`

**Created**: 2026-12-30

**Status**: Approved (#149)

## Context

`as` reads a value inside a `Json` (089), and was refused for anything else (`ORM675`). It becomes the one way to say
another type for a value. What converts by itself (`Int` with `Long` or `Decimal`) goes on doing so.

```goql
select {
  rate = p.done as Decimal / p.total      # 1 / 3 is 0 with Int, and 0.333333333333 with Decimal
  label = "A-" + (p.number as String)     # a number does not join a text by itself
  number = p.code as Int                  # Int?: null when the text is no whole number
}
```

## Requirements

- **FR-001**: `value as Type` binds as it does for a `Json`: tighter than every operator, looser than `["key"]`.
- **FR-002**: What it takes, and what it gives:

| From | To | Result |
| --- | --- | --- |
| a number | a wider number, which holds every value of it | the same value; null stays null |
| `Short`, `Int`, `Long` | `String` | its digits |
| `Uuid` | `String` | lower case, with hyphens |
| `String` | a number, `Uuid`, `Bool`, `Date` | always optional: null when the text is not one |
| a `scalar` | its base, and back | the same value |

- **FR-003**: Everything else is refused where it is written (`ORM668`), with what to write instead. Among it: a number to
  a narrower one; `Decimal`, `Float` and `Double` to `String`, which the two databases write with other digits; `DateTime`
  to `Date`, which depends on the time zone.
- **FR-004**: A cast to the type that the value already has is refused, and says so (`ORM669`).
- **FR-005**: No cast fails when the statement runs, on either database, whatever the text holds. This is about texts and
  about the values of a type: what another program wrote in a column of another database type and is no value of the
  member, as `NaN` or a number out of range in the `numeric` column of an `Int`, fails as reading that member does.
- **FR-006**: A text is a value exactly when it is written as Goodb writes it, the same on both databases:

| To | The text |
| --- | --- |
| `Byte`, `Short`, `Int`, `Long` | digits, `-` before a negative one, no zero in front, within the range |
| `Decimal` | the same, and a point with digits after it; no more digits than a `Decimal` holds |
| `Float`, `Double` | as `Decimal`, at most 1,100 characters; neither beyond the range nor so small that it would be zero |
| `Uuid` | 36 characters, lower case, with hyphens |
| `Bool` | `true` or `false` |
| `Date` | `2026-12-30`, a day that there is |

  No spaces, no `+`, no thousands, no exponent, and no `-0`.
- **FR-007**: It is refused where a `Json` is not read either (`ORM674`): a check, a policy, an index, a default and a
  migration.

## Decisions

What the issue leaves open takes the reading that refuses, which a later version can lift.

- `Int` to `Float`, `Long` to `Float` and `Long` to `Double` are refused: "the same value" does not hold for them. They go
  on converting by themselves.
- `Byte` to `String` is not in the table, so it is refused; `(x as Int) as String` says it.
- A scalar goes to its base and to nothing else, and only its base goes to it: `(x as Int) as String`.
- The item of a `Map` is of the base of its scalar, as the C# type of the collection is: `(p.sizes["k"]) as Int` over a
  `Map<String, Size>` is `ORM669`, and it goes where an `Int` goes.
- A part of a composite key that a parameter or a binding holds is not read alone, with a cast or without, so there is
  nothing to cast; the part is a parameter of its own.
- A scalar is not checked against its `@min` and the like, as a value that is read is not.
- A value inside a `Json` goes on having the nine types of 089.

## Order of the work

One row of the table at a time, each with its test on both databases: numbers, digits, `Uuid`, texts, scalars. Then
completion and hover, the grammars, the guides, `llms.txt` and `tooling/RELEASES.md`.
