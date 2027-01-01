---
title: "What a view in an old migration means is settled at its own line, and the call wins unless distinct values alone fit there"
author: Daniel
date: 2027-01-01
branch: fix/issue-346
cost: { minutes: 28, tokens: 59441 }
id: l-2940c307
scope: repo
status: active
src: agent
touches:
  - contributing/migrations.md
  - src/Goodb.Language/Replay/ReplayedViewRules.cs
  - src/Goodb.Language/Replay/ViewStatements.cs
  - src/Goodb.Migrations/Authoring/Planning/MigrationPlanner.cs
  - tests/Goodb.Language.Tests/Replay/ViewCallReplayTests.cs
  - tests/Goodb.Migrations.Tests/Authoring/CreateViewCallTests.cs
  - tests/Goodb.Providers.ConformanceTests/ViewCallMigrationConformanceTests.cs
---

## Decided
A "select distinct (…)" in a view of a migration may be a call or distinct values. The replay takes one at the statement: distinct values only where they fit and the call does not, and the call everywhere else. A file that was applied cannot be written again, so it has to stay readable. Where neither fits yet, as the view names what a later statement makes, it is the call, and the end of the file refuses it if the function does not take the value.

## Tried and ruled out
- Waiting for the first state that one of the readings fits, for a view above what it names: it needed a list of open views in the replay. "create" writes an entity before the view that reads it, so only a file by hand could need it, and that one gets an error, not another meaning.
- Taking distinct values where neither reading fits yet: a call in such a file would become another query, without any error.
- Settling it after the statements that follow: an alteration of an entity takes its states while it runs, so the last state could have the reading that does not fit.
- Telling people to write an "alter view" with the same query to make the database follow the new reading: it runs nothing, since the SQL is compared with what the migrations made. Drop and create it.

## Watch out
- A view that does not fit a state is passed over when the SQL is made. A test of the replay alone passes; only one that applies the file and reads the view shows it.
- Data statements of a migration take no query, so a view can only be the entity that they write.

In the code: ViewStatements.ModelAt and ReplayedViewRules.IsRead; ViewCallMigrationConformanceTests applies such files on both databases.
