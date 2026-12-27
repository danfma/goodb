---
title: "What an application gets back from a batch is a struct over the provider's object, never an interface or a second object"
author: Daniel
date: 2026-12-27
branch: fix/batch-surface
cost: { minutes: 45, tokens: 344603 }
id: l-71eddfe3
scope: repo
status: active
src: agent
touches:
  - src/Goodb.Abstractions/Querying/BatchClaim.cs
  - src/Goodb.Abstractions/Querying/StatementBatch.cs
  - src/Goodb.Core/Persistence/Session.cs
  - tests/Goodb.Providers.ConformanceTests/BatchedMutationConformanceTests.cs
  - docs/architecture.md
  - specs/053-batched-commands/spec.md
  - tests/Goodb.Providers.ConformanceTests/ReceivedStatements.cs
  - src/Goodb.Abstractions/Sessions/ISession.cs
  - src/Goodb.Abstractions/Providers/AdmittedStatement.cs
  - tests/Goodb.Core.Tests/BatchSurfaceTests.cs
---

## Decided
The application's result handles are structs holding the object the provider answers. That keeps one allocation per statement and leaves no cast from one side to the other. The engine reaches the batch internals through InternalsVisibleTo rather than through new public members, since widening later breaks nobody and narrowing does.
A batch is taken atomically by one call before the session changes it, and counts as sent from the moment it is handed to the provider, whatever comes back.

## Tried and ruled out
- One object with two interfaces: a cast reaches the provider side.
- A second object for the application: an extra allocation per statement.
- "Already answered" as the guard against resending: a first row that C# cannot read answers nothing although the database wrote it.
- Check, then admit, then send as separate steps with a plain flag: two sessions could send the same batch.

## Watch out
A refusal by the provider or the database counts as sent; only what the session refuses itself leaves the batch runnable. Making the port take another statement type only breaks providers written for the old port; a new one can still ignore what is left to the role.

In the code: src/Goodb.Abstractions/Querying/StatementBatch.cs, BatchClaim.cs, Providers/BatchedStatement.cs, Providers/AdmittedStatement.cs, src/Goodb.Core/Persistence/Session.cs
