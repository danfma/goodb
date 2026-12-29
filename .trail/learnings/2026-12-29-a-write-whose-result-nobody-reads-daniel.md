---
title: A write whose result nobody reads has to check by itself that it wrote its row
author: Daniel
date: 2026-12-29
branch: feat/explicit-streams
cost: { minutes: 27, tokens: 556892 }
id: l-af805fb1
scope: repo
status: active
src: agent
touches:
  - docs/guides/queries-and-mutations.md
  - specs/081-explicit-streams/spec.md
  - src/Goodb.Language/Command/PlannedMutation.cs
  - src/Goodb.SourceGeneration/Command/CollectionWriteEmitter.cs
  - src/Goodb.SourceGeneration/Command/KeepInsertEmitter.cs
  - src/Goodb.SourceGeneration/Command/MissingRowWriter.cs
  - src/Goodb.SourceGeneration/Command/StatementSequenceEmitter.cs
  - tests/Goodb.Providers.ConformanceTests/AtomicBlockConformanceTests.cs
  - tests/Goodb.Providers.ConformanceTests/schema/atomics.goql
  - tests/Goodb.SourceGeneration.Tests/InsertCountTests.cs
---

## Decided
A plain insert without returning gives a count. Where the insert has no name and is not the last command of its mutation, nobody sees that count, so the generated method compares it with zero, forbids the commit and throws. The last command gives the zero to the caller, who can see it.

## Tried and ruled out
Asking for the key again only to notice a missing row: it brings back RETURNING, and with it the right to SELECT and the SELECT policy that the counting insert was made to avoid.

## Watch out
The conformance schema had been changed to bind the first insert to a name, which kept the old test green while the guarantee was gone. When a change of the language edits the schemas of old tests, look for edits that go beyond the new syntax: they can hide a lost guarantee. A trigger that suppresses the row is the case that shows it, on both databases.

In the code: PlannedCommand.CountsARowThatHasToBe, MissingRowWriter, AtomicBlockConformanceTests (the "suppressed" cases), schema/atomics.goql.
