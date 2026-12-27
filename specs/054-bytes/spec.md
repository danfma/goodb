# Feature Specification: `Bytes`

**Feature Branch**: `054-bytes`

**Created**: 2026-12-26

**Status**: Draft

## Context

A schema has no type for a file, a digest or a key of a cipher. `Bytes` is one.

```goql
entity Attachment {
  id: Uuid @primary;
  content: Bytes @max_length(1048576);
  digest: Bytes @unique;
  preview: Bytes?;
}
```

## Requirements

### The type

- **FR-001**: `Bytes` is `byte[]` in C#, `bytea` on PostgreSQL and `BLOB` on SQLite.
- **FR-002**: It is written where a value type is: a member, a `scalar`, an `alias`, a parameter (optional, or a
  `List<Bytes>`), a function of the database, a result, `returning`, shapes and collections, `into` and `with`.
- **FR-003**: An empty value is not a missing one, on both databases.
- **FR-004**: In a collection of a shape, SQLite sends JSON (018), which holds no bytes. Each value travels as its
  hexadecimal text (`hex`), NULL stays NULL, and the reader decodes it from the UTF-8 of the JSON. A list that `in`
  takes travels the same way and is read with `unhex`. PostgreSQL sends a `bytea[]` and takes one.
- **FR-005**: No value is boxed by the generated code, and none is copied where the driver does not ask for it.

### What can be done with it

- **FR-006**: `==` and `!=` compare the content, in the database. `x in list` takes a list parameter.
- **FR-007**: `Length` counts bytes, written `a.content.Length` as for a `String` and in C#, or `a.content.Length()`.
- **FR-008**: These are refused, each with the diagnostic that refuses the same of a `Json` or of a value that has no
  text: order comparisons and `order by` (ORM041), `Min` and `Max`, the methods of text, arithmetic, `@regex`,
  `@one_of`, `@min`, `@max` and `@range` (ORM030), a literal, `@default`, and `Bytes` as an element or a key of a value
  collection. No new diagnostic is added.
- **FR-009**: `@max_length`, `@min_length` and `@length` count bytes: `octet_length` on PostgreSQL and `length` on
  SQLite. `@unique` works.
- **FR-010**: A `Bytes` identifies nothing: no `@primary` (also as a part of one), `@concurrency`, `key:` of a `Map`,
  member that orders a `List` or part that a reference shares (`ORM351`), which a key may name. C# compares a `byte[]` by reference, so `GetAsync`, a keyed set and a map would not find
  what is there.

### Around the language

- **FR-011**: Migrations (`create`, `script`, `baseline`, a column added to a table with rows) take the type. A
  required column has no literal to fill the rows that exist with, so `create` writes three steps: optional, `todo;` for
  the SQL that fills it, and required.
- **FR-012**: The language server, both grammars and the Zed pins know the name.
- **FR-013**: The guides say how a session runs SQL written by hand, with what it does not check, and which names of PostgreSQL
  are syntax and no functions of the schema. Both came up while bytes were read by hand, and `OwnSqlConformanceTests` holds them.

## Out of scope

- Streaming a value in or out, a literal of bytes, and functions on bytes (hashes, slices).
- Comparing the generated records by content: record equality compares the references of the arrays.
