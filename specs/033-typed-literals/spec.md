# Feature 033: literals of `Uuid`, dates, times and JSON

## Problem

A text compared with a `Uuid`, `DateTime`, `LocalDateTime`, `Date` or `Time` member was refused (`ORM065`), so such a
value could only come as a parameter. A migration (031) has no parameters, so "delete the sessions that ended before a
date" could not be written. This is piece K of the phases of 031.

The values of `insert` and `update` already took these literals when assigned directly; the refusal was in every
expression: `where`, comparisons, `in`, `c ? a : b`, `??`, and computed values.

## Requirements

- **FR-001** A text literal is a value of `Uuid`, `DateTime`, `LocalDateTime`, `Date` or `Time`, or of a custom scalar over
  one of them, where the other side of a comparison, the list, the other branch or the assigned member has that type.
- **FR-002** The text is checked at build time, with the parsers that check a `@default` (029) and a constraint. A `DateTime`
  needs an offset; a `LocalDateTime` must not have one.
- **FR-003** A text that is not a value of the type is an error at the literal, which states the expected form: `ORM270`
  (`Uuid`), `ORM271` (`DateTime`), `ORM272` (`LocalDateTime`), `ORM273` (`Date`), `ORM274` (`Time`). A value assigned
  directly keeps `ORM046`, `ORM050` and `ORM058`, and a `check` keeps its own.
- **FR-004** The database receives what it receives for a parameter of the type.
- **FR-005** A text taken as a `Json` or a `JsonText` is a JSON document, in every expression, in a value assigned directly
  and in an argument of `@default` or of a constraint. A `Json` also takes no `\u0000` and no half of a surrogate pair,
  which `jsonb` refuses; a `JsonText` keeps them. Nor does a `Json` take a number that `jsonb`, which keeps it as a
  `numeric`, cannot hold: more than 131072 digits before the point or more than 16383 after it, once the exponent has
  moved the point, or an exponent beyond 1073741823 either way. A zero has no digits before the point and keeps those
  after it. A `JsonText` keeps any number. Another text is `ORM290` at the literal, with an example. A value
  assigned directly keeps `ORM058`, and so do a `check` and the other constraints. A `JsonText` has no comparison, so a
  text compared with one stays `ORM041` (`ORM030` in a `check`).

## Design

The literal is converted at build time to the C# value (`LiteralValue`, which `insert` and `update` already used) and bound
as a parameter, as number and text literals in a `where` are. The provider writes it with the code that writes a
parameter, so the forms cannot differ. This matters on SQLite, where these values are texts or numbers and another form
compares wrongly without an error. No SQL literal is written and no renderer or provider changes.

`JsonDocumentText` is the one check of a JSON document, used by the literals and by the constraint arguments. It is
hand written, since the generator has no JSON reader, and reads any JSON value, with strings and objects: GoodbQL writes a
quote as `\"`. It keeps what is open in a stack, so that a deeply nested text cannot overflow the compiler.

## Out of scope

Literals in `.goml` data statements (031, piece L), where the value has to be written into the SQL.
