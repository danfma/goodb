# Feature 033: literals of `Uuid`, dates and times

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

## Design

The literal is converted at build time to the C# value (`LiteralValue`, which `insert` and `update` already used) and bound
as a parameter, as number and text literals in a `where` are. The provider writes it with the code that writes a
parameter, so the forms cannot differ. This matters on SQLite, where these values are texts or numbers and another form
compares wrongly without an error. No SQL literal is written and no renderer or provider changes.

## Out of scope

`std::now()` in a `where`; literals in `.goqm` data statements (031, piece L), where the value has to be written into the
SQL; the check of a `Json` literal in a comparison, which is not made (a text that is no JSON document reaches the
database).
