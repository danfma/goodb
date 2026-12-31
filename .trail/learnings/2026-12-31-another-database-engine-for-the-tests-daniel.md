---
title: "Another database engine for the tests barely shortens a pull request, and the server of the tests already does not wait for the disk"
author: Daniel
date: 2026-12-31
branch: ci/issue-212
cost: { minutes: 30, tokens: 121557 }
id: l-91abceeb
scope: repo
status: active
src: agent
touches:
  - ".github/workflows/test-engines.yml"
  - tests/Goodb.Testing.PostgreSql/PostgresEngine.cs
  - tooling/ci/engines/measure.cs
  - tooling/ci/engines/start.sh
  - tooling/ci/engines/summary.py
  - tooling/ci/engines/run.sh
  - tests/Goodb.Testing.PostgreSql/PostgresDatabase.cs
  - tests/Goodb.Testing.PostgreSql/PostgresServer.cs
  - tooling/ci/engines/classes.py
  - tooling/ci/engines/profile.sh
---

## Decided
The tests can choose their server, so that engines can be compared, and the gate stays on the real PostgreSQL. Over the last 20 green pull requests, the suites that open no database take as long as those that do: with every PostgreSQL suite at zero seconds, the median pull request would end about one minute earlier. The suites of the language and the lint check have to shrink first.

## Tried and ruled out
- Turning durability off to be faster: the library that starts the container already does it, which the server confirms. Only the folder of the data in memory is left to gain.
- pgmem 0.2.4 in place of PostgreSQL: whoever logs in is a superuser, so a login with a common role reads and writes the rows of another tenant, which PostgreSQL refuses. A test of isolation there proves nothing.
- Comparing engines on different runners: the same suite took from 402 to 785 seconds on them. The engines run in turns on one runner.

## Watch out
- Some tests start a PostgreSQL of their own and pass on every engine. They have to be counted apart, and so do those of SQLite.
- pgmem and pgrust speak the SQL of PostgreSQL 18, and the tests run on 16: they take SQL that 16 refuses.
- The limit of time of the test runner writes no results file. The count of a run that was cut comes from its detailed output.
- A server given from outside has to be new for each run, since roles belong to the whole server.

In the code: GOODB_TEST_POSTGRES (empty, memory, or a connection string) in tests/Goodb.Testing.PostgreSql; tooling/ci/engines; Testcontainers.PostgreSql 4.14.0 passes fsync=off, synchronous_commit=off and full_page_writes=off.
