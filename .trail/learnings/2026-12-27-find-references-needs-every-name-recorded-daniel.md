---
title: "Find references needs every name recorded during the diagnosis, not on request"
author: Daniel
date: 2026-12-27
branch: 039-references
cost: { minutes: 43, tokens: 384662 }
id: l-596d96b7
scope: repo
status: active
src: agent
touches:
  - CLAUDE.md
  - src/Goodb.Language/Documentation/FileAlone.cs
  - src/Goodb.Language/Names/NameReferences.cs
  - src/Goodb.Language/Parsing/UnitParser.cs
  - src/Goodb.Language/Projects/ProjectCheck.cs
  - docs/guides/language-server-zed.md
  - specs/039-language-server/spec.md
  - src/Goodb.Language/Command/MutationJudge.cs
  - src/Goodb.Language/Names/NameIndex.cs
  - src/Goodb.Language/Query/QueryJudge.cs
---

## Decided
The language server records the names of every file of a project on each diagnosis, and describes declarations (hover text, unit signatures) only for the open files. Answering references is then a lookup.

## Tried and ruled out
Computing the names when references is asked for: it needs a whole project check, about 0.8 to 1 s under JIT on the conformance schemas, far above the 50 ms limit. Recording every name cost about 4% of an edit, measured under JIT; AOT was not measured.

## Watch out
An earlier spec note measured this as far more expensive (92 to 127 ms) when descriptions were recorded too. Keep descriptions limited to open files.

In the code: ProjectDiagnosis builds NameIndex with `describes:`; tooling/language-server/measure.py asks for references.
