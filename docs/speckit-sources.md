# SpecKit Sources

This page maps documentation claims to source artifacts. It is meant to make documentation drift visible during review.

## Primary Sources

| Source | Used for |
| --- | --- |
| `.specify/memory/constitution.md` | Governing principles, compatibility surfaces, AOT/performance constraints, documentation and tooling expectations. |
| `AGENTS.md` | What every coding agent reads first: the map of the projects, the commands and the conventions. |
| `contributing/` | What the code does not say, by subject. |
| `specs/001-orm-aot-sourcegen/` | AOT-first ORM direction, GoodbQL schema model, generated entities, `Ref*` relationship model, PostgreSQL reference provider, source layout. |
| `specs/002-immutable-command-dml/` | Immutable command-driven write direction, reduced mutable change-tracking model, authored write units. |
| `specs/003-linq-dql-grammar/` | Query/mutation grammar (amended by `016`: `from alias in Entity`, parameters by name), generated method naming, removed forms, `returning`, operator status, `with` design history. |
| `specs/004-raw-string-sql/` | Generated SQL raw string literal decision and constraints. |
| `specs/005-sqlite-nmemory-providers/spec.md` | SQLite/dialect direction, provider status caveats; its NMemory deferral is superseded: NMemory is no longer planned (no SQL, and what imitates PostgreSQL is not PostgreSQL). |
| `samples/Goodb.Sample.Quickstart/schema/app.goql` | Schema examples. |
| `samples/Goodb.Sample.Quickstart/schema/app.goql` | Query/mutation examples. |
| `samples/Goodb.Sample.Quickstart/Program.cs` | Generated C# surface usage and database-optional sample flow. |
| `build.sh` | Local build/test entry point. |
| `global.json` | .NET SDK version. |
| `Goodb.slnx` | Project layout. |
| `Directory.Packages.props` | Central package versions and test/build tooling. |

## Claim Map

| Documentation topic | Main docs | Source basis |
| --- | --- | --- |
| README overview and differentiators | `README.md` | Constitution, `001`, `002`, `003`, current `src/` layout. |
| README status and prerequisites | `README.md`, `docs/status.md` | `global.json`, `build.sh`, `Goodb.slnx`, `001`, `004`, `005`, current source tree. |
| Getting started sample | `docs/getting-started.md` | `samples/Goodb.Sample.Quickstart/`, `003` grammar contract. |
| Schema language | `docs/guides/schema-basics.md`, `types-and-constraints.md`, `references-and-collections.md`, `custom-types-and-database-features.md` | `001` plan/data-model/contracts, sample `.goql`. |
| Query and mutation language | `docs/guides/queries.md`, `shapes-joins-and-subqueries.md`, `mutations.md`, `advanced-units.md` | `002` write design, `003` grammar/generated-code contracts, sample `.goql`. |
| Naming and generated code | `docs/guides/naming-and-generated-code.md` | `001` plan, `003` plan/contracts, sample program. |
| Architecture | `docs/architecture.md` | `001` plan, constitution, `Goodb.slnx`, current `src/`, `samples/`, and `tests/`. |
| Provider status | `docs/status.md`, `docs/architecture.md`, `docs/design-decisions.md` | `001` PostgreSQL direction, current provider projects, `005` SQLite/NMemory spec. |
| Design decisions | `docs/design-decisions.md` | Constitution plus SpecKit features `001` through `005`. |

## Drift Review Notes

- Prefer the latest clarified design when older artifacts contain superseded wording.
- Prefer current source/tests when a SpecKit contract says a capability is "planned next" but the source has since implemented it.
- Mark designed-but-unimplemented capabilities as Planned or Deferred.
- Mark examples as Illustrative when they are not copied from current sample/test files or not end-to-end verified by this documentation feature.
