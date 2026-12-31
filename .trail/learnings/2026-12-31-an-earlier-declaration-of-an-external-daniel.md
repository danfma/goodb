---
title: An earlier declaration of an external table refuses only what the last declaration would refuse too
author: Daniel
date: 2026-12-31
branch: fix/issue-331
cost: { minutes: 49, tokens: 301156 }
id: l-7aad12d7
scope: repo
status: active
src: agent
touches:
  - docs/guides/migrations.md
  - specs/099-views/spec.md
  - src/Goodb.Migrations/Applying/AskedExternal.cs
  - src/Goodb.Migrations/Applying/ExternalDeclarations.cs
  - src/Goodb.Migrations/Applying/PostgreSql/PostgreSqlExternalQuestion.cs
  - src/Goodb.Migrations/Applying/Sqlite/SqliteExternalQuestion.cs
  - tests/Goodb.Providers.ConformanceTests/ExternalOrderConformanceTests.cs
  - src/Goodb.Migrations/Applying/ExternalTableCheck.cs
  - contributing/migrations.md
  - src/Goodb.Migrations/Applying/ExternalQuestions.cs
---

## Decided
Each declaration of an external table or view is asked for right before its file, or before anything runs when no pending SQL comes before it. The last is asked for whole. An earlier one is held against the last one alone: files between the two are over that table, so it must be looked at, but the database may already be past it.

## Tried and ruled out
- Asking for the last declaration alone: files before it ran over a table of the wrong type, and a baseline recorded a table that was not there.
- Joining the declarations that are asked for before all into one question: an older one then let through what a newer one refuses.
- Excusing only a missing table when the last declaration gives another name: an owner may leave a compatibility view under the old name, and the run was refused for it.

## Watch out
- Compare the name that the database has, not the schema of the module: SQLite has no schemas, so a rename of a module looked like a new declaration.
- The tests of an interrupted command fail when the suite is started in the background of a shell script, which ignores the interrupt signal. Run that suite in the foreground.

In the code: `ExternalDeclarations`, `AskedExternal.HeldBy`, `AskedExternal.UnderLastName`, `ExternalOrderConformanceTests`; the interrupted ones are in `tests/Goodb.Migrations.FunctionalTests`.
