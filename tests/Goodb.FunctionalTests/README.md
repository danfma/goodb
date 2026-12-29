# Goodb.FunctionalTests

A TUnit project that **demonstrates** Goodb's capabilities and **is** part of the project's own
functional/regression suite. Every capability is a named `[Test]` use case that manipulates real data
against an ephemeral PostgreSQL database and asserts the outcome — including constraint violations
being rejected by the live database.

## Requirements

- .NET 11 SDK.
- **A running Docker daemon** — the suite provisions PostgreSQL via Testcontainers
  (`postgres:16-alpine`). No Docker → the tests cannot run.

## Run

```bash
# Whole solution (CI-equivalent):
dotnet test --solution Goodb.slnx -c Release

# Just this project:
dotnet test tests/Goodb.FunctionalTests/Goodb.FunctionalTests.csproj -c Release

# One domain (TUnit tree-node filter):
dotnet test tests/Goodb.FunctionalTests/Goodb.FunctionalTests.csproj --treenode-filter "/*/*UseCases.Todo*/*/*"
dotnet test tests/Goodb.FunctionalTests/Goodb.FunctionalTests.csproj --treenode-filter "/*/*UseCases.Scheduling*/*/*"
```

## Layout

```text
Domain/      GoodbQL (.goql)      for the modules + user-owned records
             → generated namespaces Goodb.FunctionalTests.Domain.Todo / .Scheduling / .Notebook
Infra/       one shared PostgreSQL Testcontainers fixture, and the class of the testing guide that gives a database to
             each test → namespace ...Infra
UseCases/
  Todo/        the [Test] demonstrations for the Todo domain        → ...UseCases.Todo
  Scheduling/  the [Test] demonstrations for the Scheduling domain  → ...UseCases.Scheduling
  Testing/     what the testing guide says, on the Notebook module    → ...UseCases.Testing
```

`Goodb.FunctionalTests.Reservations`, beside this project, is a domain with no reference to Goodb, which a query of the
scheduling module fills through `into`.

Each domain is a separate GoodbQL **module** (its own DB schema), so all apply to one database
without table collisions. `Infra/PostgresFixture` starts the container once for the whole assembly. The `notebook` module,
with its policy, is used by `UseCases/Testing`, each test of which takes a database of its own.

## What it demonstrates

| Capability | Where |
|---|---|
| CRUD (insert/read/update/delete) | `UseCases/Todo/CrudUseCases` |
| Full-entity query + flat projection | `UseCases/Todo/QueryUseCases` |
| Uniqueness + value-bound check constraints (enforced) | `UseCases/Todo/ConstraintUseCases` |
| Custom scalar with inherited length constraints (enforced) | `UseCases/Todo/CustomScalarUseCases` |
| To-many shaped read (JSON aggregation, 1 round-trip) | `UseCases/Todo/ShapedReadUseCases` |
| Relationship navigation + FK id scalar | `UseCases/Scheduling/RelationshipUseCases` |
| Entity inheritance/composition (flattened) + inherited check | `UseCases/Scheduling/InheritanceUseCases` |
| Multi-member unique + entity-level check (enforced) | `UseCases/Scheduling/ConstraintUseCases` |
| To-one shape + to-many shapes (backlink) | `UseCases/Scheduling/ShapedReadUseCases` |
| Projection into a user record (`into`) + mutation-level `with` value flow | `UseCases/Scheduling/ProjectionUseCases` |
| A database for each test from a template, a policy with the role of the application, a transaction for each test ([guide](../../docs/guides/testing.md)) | `Infra/TestDatabases`, `UseCases/Testing` |

> Note: query-level `with`/CTEs and nested-in-nested collection shapes are not in the current
> generator grammar; `with` is demonstrated in the mutation form and to-many shapes are single-level.
