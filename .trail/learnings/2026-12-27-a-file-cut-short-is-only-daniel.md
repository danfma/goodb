---
title: "A file cut short is only judged by the project check, so test what an unfinished unit says there"
author: Daniel
date: 2026-12-27
branch: 078-coalesce-assignment
cost: { minutes: 76, tokens: 617438 }
id: l-80deca69
scope: repo
status: active
src: agent
touches:
  - specs/078-coalesce-assignment/spec.md
  - src/Goodb.Language/Expressions/PredicateTranslator.cs
  - src/Goodb.Language/Ir/Dialects/CheckSqlWriter.cs
  - src/Goodb.Language/Ir/Dialects/ICheckSqlDialect.cs
  - src/Goodb.Language/Ir/Dialects/PostgreSqlArithmetic.cs
  - src/Goodb.Language/Ir/Dialects/PostgreSqlCheckSql.cs
  - src/Goodb.Language/Ir/Dialects/SqliteCheckSql.cs
  - src/Goodb.Language/Ir/SqlIr.cs
  - src/Goodb.Language/Ir/SqlRewriter.cs
  - tests/Goodb.Language.Tests/Replay/Schemas/Goodb.Providers.ConformanceTests.goml
---

## Decided
A test about what a half-written unit reports has to run the whole project check, not the source generator.

## Tried and ruled out
Comparing generator diagnostics of truncated files: they show only the syntax error, so the test passed while the language server said more.

## Watch out
A new way of reading the value of an assignment also has to record where the text ends, or follow-on diagnostics are not suppressed.

In the code: `ProjectCheck.Run`, `UnitParser.NoteCutShort`, `UnfinishedConsequences`, `CoalesceAssignmentUnfinishedTests`.
