# Feature Specification: A Date and Time Without a Zone

**Feature Branch**: `021-local-date-time`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: "UTC is the safe default for `DateTime`, and the schema has to be able to choose otherwise." As with `Json` and `JsonText`
(020), the choice is a type, visible in the schema and in every comparison, not a hidden switch.

## Context

A `DateTime` is an instant: it is stored in UTC, and a value that does not say its zone is refused. Some values are not instants. An
appointment at 09:00 or the opening hour of a shop is what the clock on the wall shows, wherever that wall is. Stored as an instant, it
moves when it is read or written in another zone, or when a government changes its daylight saving rules.

## Requirements

- **FR-001**: `DateTime` stays the default and does not change: an instant, in UTC.
- **FR-002**: `LocalDateTime` MUST give back the date and time it was given, to the microsecond: `timestamp without time zone` on
  PostgreSQL, `TEXT` on SQLite as `yyyy-MM-dd HH:mm:ss.ffffff`, so that the order of the texts is the order of the values. Both types
  are `System.DateTime` in C#, and a `LocalDateTime` is always read with `Kind = Unspecified`.
- **FR-003**: Writing an `Unspecified` value to a `LocalDateTime` is the normal case. A `Utc` or `Local` value MUST be refused with an
  `ArgumentException` that explains why, before anything is sent. In a mutation with `with` bindings, before its first statement.
- **FR-004**: Mixing the two types MUST be a build error (ORM048): a parameter of one type compared with or assigned to a member of the
  other, and a `check` that compares a member of one with a member of the other. A `with` binding of one type assigned to the other is
  ORM044, as any other mismatch of types.
- **FR-005**: `std::now()` is an instant, so assigning it to a `LocalDateTime` MUST be a build error (ORM049).
- **FR-006**: A literal given to a `LocalDateTime` is ISO 8601 without an offset (`"2024-01-31T09:00:00"`), in mutations and in
  constraints; anything else is a build error (ORM050).
- **FR-007**: `LocalDateTime` MUST work wherever `DateTime` works: members, optional members, keys and references, parameters, shapes,
  collections, `into`, custom scalars, constraints, DDL and migrations.

## Limits

- Changing a member from one type to the other alters a column. `migration create` reports it, as every other change of type, and does
  not convert the values: which zone they are in is something only the application knows.
- A parameter that is not used to filter or assign is not checked against any member.
- SQLite stores whatever it is given. Text that another tool wrote with an offset is read converted to UTC.
- `DateTime.MinValue` and `DateTime.MaxValue` are `-infinity` and `infinity` on PostgreSQL, as for a `DateTime`.
