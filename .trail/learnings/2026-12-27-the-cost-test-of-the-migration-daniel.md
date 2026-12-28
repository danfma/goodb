---
title: "The cost test of the migration replay compares growth with itself, not with a clock"
author: Daniel
date: 2026-12-27
branch: fix/replay-time
cost: { minutes: 1, tokens: 1802 }
id: l-68bda630
scope: repo
status: active
src: agent
touches:
  - tests/Goodb.Language.Tests/Replay/TotalReplayTests.cs
  - src/Goodb.Language/Replay/ReplayedDatabase.cs
---

## Decided
The replay cost test times one migration of N statements against the same statements in eight migrations of N/8, best of a few rounds. A linear replay takes about the same time on both sides, so a busy machine slows both alike. A time budget failed CI once with no code change.

A statement that touches the whole of something that grows (all members of one entity, all entities of a renamed module) costs with the square of the file, because entity models are immutable and a module rename moves every table. Those shapes only fail above quadratic growth.

A module rename rewrites only the references whose written text changes. Making it linear would need lazy per-module touch and table placement plus an index of references from other modules: not worth it for how many renames a real migration has.

## Tried and ruled out
- 1,600 statements for the shapes with a flat cost per statement: a quadratic scan stayed under the bound, so they use 6,400.
- A small quadratic term (tens of nanoseconds per entity per statement) still passes; no ratio at this size sees it.
- Measuring the parts first: cold code inflated them and loosened the test, so the whole goes first.
- Filtering referrers before sorting them: a small further gain, not worth a new overload.

## Watch out
A regression that makes everything slower by one factor passes in every shape: both sides of the ratio grow. A linear shape measures from 1 to 3, not 1: what is held at once costs the collector.

In the code:
- tests/Goodb.Language.Tests/Replay/TotalReplayTests.cs: Costs_no_more_than_the_length_of_the_migrations
- src/Goodb.Language/Replay/ReplayedDatabase.cs: WriteAnew, MovingTables
