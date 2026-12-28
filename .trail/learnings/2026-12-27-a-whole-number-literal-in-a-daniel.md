---
title: "A whole-number literal in a query is bound as a typed parameter, so SQLite divides it correctly there"
author: Daniel
date: 2026-12-27
branch: fix/small-defects-5
cost: { minutes: 1, tokens: 1711 }
id: l-326d6d28
scope: repo
status: active
src: agent
touches:
  - src/Goodb.Language/Ir/Dialects/SqliteRenderer.cs
---

## Decided
No change to queries or mutations for `(ratio ?? 3) / 2` over a Double on SQLite: the fault found in checks does not happen there.

## Tried and ruled out
A conformance test on both databases over a query, a select, a set, a Float and parameters passed on SQLite without any fix: every literal of a unit is a parameter of the type it was given, which SQLite takes as REAL.

## Watch out
Only text that inlines literals, as a definition does, can divide as integers. Look at how a literal reaches the database before adding a CAST to a unit.

In the code: `SqliteRenderer` (src/Goodb.Language/Ir/Dialects/SqliteRenderer.cs); the generated SQL reads COALESCE("ratio", @p1) / @p2.
