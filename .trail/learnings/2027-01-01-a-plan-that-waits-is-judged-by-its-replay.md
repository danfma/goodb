---
title: "Whether a new external key can wait is judged by replaying both plans, never by a rule that foresees it"
author: agent
date: 2027-01-01
branch: fix/issue-287
id: l-287a5e01
scope: repo
status: active
src: agent
touches:
  - src/Goodb.Migrations/Authoring/Planning/ClosedPlan.cs
  - src/Goodb.Migrations/Authoring/Planning/KeptReferences.cs
  - src/Goodb.Migrations/Authoring/Planning/SchemaBeforeKeys.cs
  - src/Goodb.Migrations/Authoring/Planning/EntityBeforeKeys.cs
  - src/Goodb.Migrations/Authoring/Planning/HeldExternalKeys.cs
  - src/Goodb.Migrations/Authoring/Planning/Blocking/ReplacedKeyRule.cs
  - tests/Goodb.Migrations.Tests/Authoring/CreateReferenceOutOfKeyTests.cs
---

## Decided
`create` first makes the plan that writes everything. It stands when it replays and every kept reference has the columns that its table has. Only then is a second plan tried, in which the new key of the external entity waits for the next migration, and that one is given only when it replays too and the plan after it has the key. Otherwise the first one is given, because its message says what is in the way. Where it replays but records other columns than the table has, it is refused.
What is new and reaches the external entity, directly or through other new entities, is left out of the schema of the first migration. The external entity itself is not blocked: it is written again with its old key where it loses a reference.

## Watch out
A plan that replays may still be wrong. A reference that is kept after the key of its target changed is recorded with the columns of the new key, the replay accepts it, and a later `drop` fails on the database. That is why the columns are compared, and not only the diagnostics.
A kept entity that comes back reads an external key as the project declares it now, because the external entity is declared before the `restore`, and a key of the project as it was.
A managed key that only becomes wider takes the columns that refer to it along, and an external one does not.
A schema that is made by taking members out of another one has to be held to the rules of a schema before its shape is read: a shape of one that breaks them is an exception, and not a diagnostic.

The tests of `create` went over a plan that was refused without seeing it, until `Schemas.Created` threw for it.

## Tried and ruled out
Giving the first plan wherever waiting does not help. It is right only where its replay fails: one that replays with wrong columns would be written without a word.
Rules that decide beforehand when a key has to wait. Three reviews found cases that they did not foresee, and each new rule brought another: a `drop` of data that was not needed, two files in place of one right file, and entities that waited for each other so that every `create` gave the same text.
Blocking the external entity and its new referrers with the `todo` that other blocked entities have. What refers to a blocked entity is blocked too, which closes a circle as soon as the external entity refers back, or another entity refers to a new one.
Choosing test cases by eye. Comparing some thousand random chains of schemas with `main`, each run until `create` has nothing left, found in minutes what the reviews had found one at a time, and showed for each difference which of the two files records columns that the table does not have.
