---
title: A refusal of a role is told from a failure by whether the database finished the role question
author: Daniel
date: 2026-12-27
branch: fix/npgsql-10
cost: { minutes: 38, tokens: 266330 }
id: l-c4f244c0
scope: repo
status: active
src: agent
touches:
  - Directory.Packages.props
  - src/Goodb.Provider.PostgreSql/RoleGate.cs
  - src/Goodb.Provider.PostgreSql/StatementEnvelope.cs
  - tests/Goodb.Providers.ConformanceTests/RolePolicyConformanceTests.cs
  - tests/Goodb.Language.Tests/Replay/HistorySchemaRuleTests.cs
  - tests/Goodb.Providers.ConformanceTests/StallingRelay.cs
  - src/Goodb.Provider.PostgreSql/PostgreSqlSession.cs
---

## Decided
Whether a failed batch was refused by a role policy is read from the command that asks about the role: if the server never completed it, the failure may be the refusal; if it did, the failure belongs to a later statement, whatever its message says.

## Tried and ruled out
Asking the exception which command failed: Npgsql 10 leaves it empty unless the connection string has Include Failed Batched Command=true, which Npgsql 9 does not know and an application's own data source may not set. Trusting the marker text alone: a user's own text can hold it.

## Watch out
The regression test passes on Npgsql 9 even without the fix, and CI only runs 9. Run it with -p:NpgsqlVersion=10.0.4.

In the code: StatementEnvelope.RefusalOf, RoleGate.AddQuestion, A_failure_of_the_statement_is_not_taken_for_a_refusal, Directory.Packages.props (NpgsqlVersion).
