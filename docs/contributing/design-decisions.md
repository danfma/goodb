# Design Decisions

This page summarizes the major decisions recorded across the SpecKit artifacts and the project constitution.

## AOT First

Goodb targets .NET 10 and Native AOT. The generator produces metadata, accessors, SQL, and materializers ahead of time so the core path does not depend on runtime code generation or runtime reflection.

Rationale: AOT applications need predictable startup, trimming compatibility, and no hidden warm-up cost.

## Build-Time SQL

GoodbQL units are compiled into SQL during source generation. Runtime values are parameters; the generated method already knows the SQL shape and result shape.

Rationale: Build-time SQL keeps the query path deterministic and reviewable, and it supports the constitution's performance and compatibility principles.

## Statically-Known Results

Queries return either full entities or generated projection types. Goodb does not return partially-populated entities.

Rationale: If a field is absent from the query result, accessing it should fail at compile time rather than becoming a runtime surprise.

## Flat Entities And Explicit Shapes

An entity holds its columns and the keys of what it refers to, with no member for the related entities. A query names the
related data that it wants in its `select` shape, and reads it in the same round trip.

Rationale: What was not asked for is not there to be read, so it cannot be taken for empty, and nothing is loaded lazily.

## Immutable, Command-Driven Writes

The design moved away from implicit mutable change tracking toward authored `mutation` units. Writes are explicit, named, generated methods.

Rationale: Command-driven writes make data mutation visible in source and align writes with the same build-time model as queries.

## Explicit Transactions

A session begins no transaction by itself: each unit commits on its own. `session.BeginTransactionAsync()` groups several units, and every call on that session then runs inside it. See [Sessions And Transactions](../guides/sessions-and-transactions.md).

Rationale: An automatic transaction costs an extra round trip on every session, even for one read. The session already owns the connection, so it can make the transaction transparent without ambient state such as `AsyncLocal`.

## LINQ/SQL-Style GoodbQL Grammar

Feature `003` replaces earlier command syntax with `query` and `mutation` blocks, explicit aliases, alias-qualified members, and symbolic operators.

Rationale: The grammar is more familiar to C# and SQL developers, and explicit aliases remove ambiguity from member references.

## Raw String SQL Literals

Generated SQL is emitted as C# raw string literals where static SQL is embedded in generated methods.

Rationale: Generated code is a surface developers may inspect. Raw string literals make quoted identifiers readable without changing SQL values.

## PostgreSQL First, One SQL Text Per Dialect

PostgreSQL is the primary reference provider. SQLite runs the same units, through a dialect of its own whose SQL is also
rendered at build time. An NMemory provider was considered and is not planned.

Rationale: PostgreSQL gives a strong real-provider reference. SQLite exercises provider abstraction without Docker and stays AOT-friendly. NMemory has no SQL, so none of what Goodb renders would run on it, and what imitates PostgreSQL is not PostgreSQL: a test that passes on an imitation says little about production, and [a real server is cheap enough to test on](../guides/testing.md).

## Constitution Principles

Goodb's constitution governs the design:

- Developer Experience First: public surfaces should be discoverable and time-to-first-success should be short.
- Interface & Compatibility Stability: public API, package compatibility, generated code, and GoodbQL are all compatibility surfaces.
- Statically-Known, Safe-by-Default Data Access: result and relationship shapes must prevent partially-loaded-data bugs.
- First-Class Tooling: build, test, diagnostics, compatibility, migration, and documentation workflows are product work.
- Performance by Default: AOT compatibility, build-time SQL, no hot-path reflection/code generation, and measurable budgets matter.
- Quality & Testing Discipline: public behavior and compatibility surfaces need automated verification.

The documentation in this feature exists because public docs are part of those same principles, not a separate afterthought.
