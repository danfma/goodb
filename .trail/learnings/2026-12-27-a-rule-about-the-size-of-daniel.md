---
title: "A rule about the size of a column is judged from the size of the type, never from the column type"
author: Daniel
date: 2026-12-27
branch: 079-sized-types
cost: { minutes: 110, tokens: 1149805 }
id: l-8bf20a8e
scope: repo
status: active
src: agent
touches:
  - docs/guides/goodbql-schema.md
  - specs/079-sized-types/spec.md
  - src/Goodb.Language/Ir/ColumnCast.cs
  - src/Goodb.Language/Replay/EntityAlteration.cs
  - src/Goodb.Language/Replay/KeptColumns.cs
  - src/Goodb.Language/Replay/SchemaState.cs
  - src/Goodb.Language/Schema/ColumnTypeChange.cs
  - src/Goodb.Language/Schema/ColumnTypeTable.cs
  - src/Goodb.Migrations/Authoring/Matching/ColumnAlteration.cs
  - src/Goodb.Migrations/Authoring/MigrationRebase.cs
---

## Decided
The size a type declares and the column type are two facts. An annotation that replaces the column type hides the size from PostgreSQL, while SQLite still enforces it, so every rule that compares old and new (create, a hand-written alter, restore) has to compare sizes as well as column types. A reference has no size of its own: it takes that of the single key it refers to. Going back to the column a type has on its own is safe only from column types whose every value it holds, because an annotation may now be on any type.
What the replay refuses without a declare, the planner of create has to refuse too, with the same facts (type, column type and size, and those of the key a reference holds). Create replays what it wrote, so a rule on one side alone does not write a bad file: it makes create fail where it should have written the declare.

## Tried and ruled out
Comparing column types alone: a smaller size under a pinned column went through silently. Reading the size from the member by name: a reference is not among the properties, so turning it into a value of the same size was refused. Deciding a cast by whether force was written: force is left out of equality on purpose, so the generator could keep stale SQL.
Adding the size check to the replay alone and testing it only with files written by hand: a kept reference whose key had since been made smaller then made create fail.

## Watch out
A column type named `char`, `character`, `nchar` or `bit` without a number means a length of one: a cast to it cuts the value without an error. A command that gives a new migration a line in the lock (lock, and rebase too) has to judge it as new, or what only recorded files may say gets recorded.

In the code: `ColumnTypeChange`, `ColumnTypeTable.IsHeldByItsOwn`, `TypeSize.Holds`, `ColumnCast`, `EntityAlteration`, `PlacedMigration.IsRecorded`.
Tests of a rule about migrations need both a file written by hand and the output of create. A part of a key of several is still judged by type and column type, not by size, on both sides.

In the code: `EntityAlteration` (replay), `ColumnAlteration` with `KeyRedefinitions` and `MigrationPlanner` (create), `CreateSizedTypeTests`.
