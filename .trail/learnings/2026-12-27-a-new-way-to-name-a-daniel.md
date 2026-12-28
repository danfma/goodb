---
title: "A new way to name a key target has to be proven on a real database, not only in the replay"
author: Daniel
date: 2026-12-27
branch: fix/widened-keys
cost: { minutes: 61, tokens: 162550 }
id: l-9f15d66f
scope: repo
status: active
src: agent
touches:
  - tests/Goodb.Language.Tests/Replay/Schemas/Goodb.Providers.ConformanceTests.goml
  - tests/Goodb.Providers.ConformanceTests/KeyPartConformanceTests.cs
  - tests/Goodb.Providers.ConformanceTests/schema/key_parts.goql
  - tests/Goodb.Language.Tests/Replay/KeyPartReplayTests.cs
  - specs/040-composite-references/spec.md
  - src/Goodb.Language/Schema/EntityMemberNames.cs
  - src/Goodb.Language/Schema/TableShapeRules.cs
  - src/Goodb.Migrations/Authoring/Comparison/EntityShape.cs
  - tests/Goodb.SourceGeneration.Tests/KeyPartNameTests.cs
  - src/Goodb.Migrations/Authoring/Comparison/EntityShapes.cs
---

## Decided
A key target of the form reference.part is kept as one dotted name in the constraint, because the constraint has to be written back by create and remove exactly as it was declared. Every place that filters or compares constraint names reads the member before the dot.
Build the solution in Debug before the format check, because the check loads the source generator from the Debug output while tests are usually built in Release. With an old Debug generator it fails on types that the generator should have made (CS0246), although the Release build passes.

## Watch out
The migration applier lowers each statement and drops constraints whose names it does not know yet, because a later statement of the same file may add them. So a new form of name disappears from the database while the replay stays correct. Only a test that applies the files to a real database and reads the catalogue shows it.
In the code: PartName; PhysicalLowering Complete and WithoutUnready; ConstraintChanges RemovalOf.
The exit code is 2 and the message names a missing type, not a stale build, because the check reports it as a compile error of the test project.
In the code: dotnet build Goodb.slnx, then dotnet format Goodb.slnx --verify-no-changes --no-restore.

## Tried and ruled out
Reading the error as a fault of the new code: the Debug build then passed with no errors and the format check exited 0, with no code change.
