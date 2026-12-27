---
title: "A warning about a schema or migration file is reported outside what was parsed, or the file stops being read"
author: Daniel
date: 2026-12-27
branch: fix/first-use-3
cost: { minutes: 30, tokens: 46394 }
id: l-d4c8002d
scope: repo
status: active
src: agent
touches:
  - src/Goodb.Language/Parsing/ExpressionParser.cs
  - src/Goodb.Language/Parsing/LineEndWarnings.cs
  - src/Goodb.Language/Parsing/UnitParser.cs
  - src/Goodb.Language/Parsing/ValueEnd.cs
  - src/Goodb.Language/Projects/MigrationCheck.cs
  - src/Goodb.Language/Projects/ProjectCheck.cs
  - src/Goodb.SourceGeneration/GoodbGenerator.cs
  - src/Goodb.SourceGeneration/Migrations/MigrationChecks.cs
  - tooling/RELEASES.md
  - docs/guides/goodbql-schema.md
---

## Decided
A new warning about a .goql or .goml file is its own pass over the text, called by the generator and by the project and migration checks that the language server uses.
The create command compares schema and migrations with CRLF read as LF, as the lock hash already did.

In the code: LineEndWarnings, ProjectCheck.Run, MigrationCheck.Run, MigrationProposal.Of, LineEnds.AsLineFeeds.

## Tried and ruled out
Putting the warning among the diagnostics of the parsed model: a schema, and a migration file, count as valid only with no diagnostic at all, so a warning there leaves the file unread.
Testing what create proposes through the test helper that plans directly: it skips the command's own path, so it cannot see how the files are read. Call MigrationProposal.Of.

## Watch out
Before the fix, create proposed to alter a check, a default or a policy whenever the schema and the migrations had different line ends, with nothing else changed.

In the code: SchemaModel.IsValid, MigrationFile.IsValid; CreateLineEndTests.
A new diagnostic id also needs a folder of its own in the parity test corpus.
