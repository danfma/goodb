---
title: "A kept column is held against the statements that run nothing, and not against a set of external entities"
author: agent
date: 2027-01-01
branch: fix/issue-389
id: l-e380e92e
scope: repo
status: active
src: agent
touches:
  - src/Goodb.Migrations/Authoring/Planning/KeptReferences.cs
  - src/Goodb.Migrations/Translation/TablesAroundStep.cs
  - src/Goodb.Language/Parsing/Migrations/MigrationFile.cs
---

## Decided
A reference that leaves is recorded with the types of the key at that line. An `external entity` or an `adopt entity` changes those types in the replay and runs nothing, so a column that one of them retypes keeps its type in the database. `KeptReferences` reads those columns from the tables before and after each such statement of the planned migration.

## Tried and ruled out
Comparing the types exactly for every target in a set: the external entities of before and after, and each entity whose key refers to one of them. It refuses files that are right. A key may hold a reference to an external entity and a part of the project that an `alter` widens, and then the column of that part is altered. The same holds where the key of the external entity itself refers to an entity of the project.

## Watch out
The types are compared as each database of the project names them. An `Int` and a `Long` are one type on SQLite, where only a change such as `Int` to `Decimal` shows.
The exact comparison of a target that is external after the migration is older and was left as it was. It still makes a key wait on SQLite alone without need, and refuses a reference to an external entity whose key follows a wider key of the project.
A reference that stays is not altered either when an external key becomes wider: its column stays an `integer` while the migrations say `bigint`. Nothing tells of it.
