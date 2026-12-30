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
| `samples/Goodb.Sample.Quickstart/schema/app.goql` | Schema, query, and mutation examples. |
| `samples/Goodb.Sample.Quickstart/Program.cs` | Generated C# surface usage and database-optional sample flow. |
| `build.sh` | Local build/test entry point. |
| `global.json` | .NET SDK version. |
| `Goodb.slnx` | Project layout. |
| `Directory.Packages.props` | Central package versions and test/build tooling. |

## Claim Map

| Documentation topic | Main docs | Source basis |
| --- | --- | --- |
| README overview and differentiators | `README.md` | Constitution, `001`, `002`, `003`, current `src/` layout. |
| Repository build, pack, and sample | `docs/contributing/index.md` | `global.json`, `build.sh`, `Goodb.slnx`, `samples/Goodb.Sample.Quickstart/`. |
| User getting started | `docs/getting-started.md`, `docs/pt/getting-started.md` | Published NuGet packages, `Goodb.Tool` migrations, `003` / `090` grammar contracts. |
| Status and capabilities | `README.md`, `docs/status.md` | `001`, `004`, `005`, current source tree. |
| Schema language | `docs/guides/schema-basics.md`, `types-and-constraints.md`, `references-and-collections.md`, `custom-types-and-database-features.md` | `001` plan/data-model/contracts, sample `.goql`. |
| Query and mutation language | `docs/guides/queries.md`, `shapes-joins-and-subqueries.md`, `mutations.md`, `advanced-units.md` | `002` write design, `003` grammar/generated-code contracts, sample `.goql`. |
| Naming and generated code | `docs/guides/naming-and-generated-code.md` | `001` plan, `003` plan/contracts, sample program. |
| Architecture | `docs/contributing/architecture.md` | `001` plan, constitution, `Goodb.slnx`, current `src/`, `samples/`, and `tests/`. |
| Provider status | `docs/status.md`, `docs/contributing/architecture.md`, `docs/contributing/design-decisions.md` | `001` PostgreSQL direction, current provider projects, `005` SQLite/NMemory spec. |
| Design decisions | `docs/contributing/design-decisions.md` | Constitution plus SpecKit features `001` through `005`. |

## Drift Review Notes

- Prefer the latest clarified design when older artifacts contain superseded wording.
- Prefer current source/tests when a SpecKit contract says a capability is "planned next" but the source has since implemented it.
- Mark designed-but-unimplemented capabilities as Planned or Deferred.
- Mark examples as Illustrative when they are not copied from current sample/test files or not end-to-end verified by this documentation feature.
