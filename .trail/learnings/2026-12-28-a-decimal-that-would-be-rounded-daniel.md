---
title: "A decimal that would be rounded is refused in C#, and every new way to send a value has to ask for that check"
author: Daniel
date: 2026-12-28
branch: merge/mac-3
cost: { minutes: 183, tokens: 912085 }
id: l-69cb0632
scope: repo
status: active
src: agent
touches:
  - tooling/RELEASES.md
  - tooling/zed-goodbql/Cargo.lock
  - tooling/zed-goodbql/Cargo.toml
  - tooling/zed-goodbql/extension.toml
  - CLAUDE.md
  - README.md
  - docs/guides/goodbql-schema.md
  - llms.txt
  - specs/079-sized-types/spec.md
  - src/Goodb.Abstractions/Mapping/DecimalPlaces.cs
---

## Decided
PostgreSQL rounds a decimal to the scale of its column without an error, so the check on decimal places runs in C# before anything is sent. The limit belongs to the value that is sent, not to the column that receives it, and it is attached before the value is wrapped in the cast that fits it to the column.

## Tried and ruled out
Checking only a parameter assigned directly to a member. Values went around it through records, items of an inserted list and the update of their conflict, items of a collection with its own table, parentheses, a value that has a fallback (`price ?? 0`), and the decimal part of a composite key. The last one is the worst: the rounded key reached another row.
Attaching the limit after the value was wrapped in its cast: the parameter was no longer visible and the check was left out silently.

## Watch out
Nothing fails when a new path forgets the limit: the value is stored rounded. A test has to send one decimal place too many on PostgreSQL, and fail with the check switched off.
Still rounded, and documented: a parameter in a branch of `? :` or as the fallback after `??`, the value of a `with` binding, and a session value.

In the code: `DecimalLimit`, `DecimalPlaces.Within`, `UnitScope.Limited`, `AssignmentTranslator.LimitOf`, `RowColumnInput.Limits`, `ListInsertEmitter`, `FitExpr`, `SizedItemConformanceTests`.
