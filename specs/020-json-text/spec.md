# Feature Specification: JSON That Keeps Its Text

**Feature Branch**: `020-json-text`

**Created**: 2026-12-24

**Status**: Implemented

**Input**: "Choosing how JSON is stored should be up to the user (`jsonb` or `json`), with its implications on what we support." The
maintainer chose two types over a constraint, because the choice changes which operations are valid.

## Context

PostgreSQL has two JSON types. `jsonb` stores the parsed document: it can be compared and indexed, but keys are reordered, repeated keys
and spacing are lost, and the escape `\u0000` is refused. `json` stores the text as received, but has no equality, no order and no index.

`Json` maps to `jsonb`. Filtering by it (`where d.data == value`) compiled and then failed on PostgreSQL with `operator does not
exist: jsonb = text`.

## Requirements

- **FR-001**: `Json` stays the default: `jsonb` on PostgreSQL, `TEXT` on SQLite.
- **FR-002**: `JsonText` MUST give back exactly the text it was given: `json` on PostgreSQL, `TEXT` on SQLite. Both types are `string` in
  C#.
- **FR-003**: `Json` MUST support `==` and `!=` in the filters of queries and mutations.
- **FR-004**: Any other comparison or a sort of a `Json`, and any comparison or sort of a `JsonText`, MUST be reported as a build error
  (ORM041). Constraints follow the same rules, on the member or on the entity, `check` included (ORM030). Neither type can be a primary
  key or a concurrency token.
- **FR-005**: The rules MUST be the same for every database, although SQLite could compare the text and PostgreSQL has an order for `jsonb`.
- **FR-006**: Migrations MUST create the same columns as the generated DDL.

## Limits

- On SQLite `Json` is text, so `==` compares the text. `{"a":1,"b":2}` equals `{"b":2,"a":1}` on PostgreSQL and not on SQLite.
- Changing a member from one type to the other alters a column. `migration create` reports it, as every other change of type.
- A constraint on a `Json` has to compare it with a string literal or another `Json`. `check (data == 1)` compiles, and PostgreSQL refuses
  the table.
- PostgreSQL refuses text that is not JSON. SQLite stores it.
- Looking inside a document (paths, containment) belongs to the language work (019, planned), for `Json` only.
