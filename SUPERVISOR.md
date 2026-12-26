# The night of 2026-12-26: diary of the supervisor

## State

- `integration/night` is at `8a520aae`, the same commit as `main`. Nothing has been brought in yet.
- The CI of that commit on `main` is green (`build`, `packages`, `grammar`, `zed-extension`).
- No pull request yet: there is no commit to propose. The first integration opens the draft.
- Parked: nothing. Waiting for the owner: nothing.

## Check that the night can work

**What came in**: nothing; `integration/night` stays at `8a520aae`. No defect of the code was found, so no code was changed.

**Verification of `8a520aae`**, everything green in one run of the whole:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 722 |
| `Goodb.Migrations.Tests` | 304 |
| `Goodb.LanguageServer.Tests` | 80 |
| `Goodb.Parity.Tests` | 207 |
| `Goodb.SourceGeneration.Tests` | 3266 |
| `Goodb.Providers.ConformanceTests` | 1373 |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier | clean |
| Packages (`tooling/packaging/verify.sh`), grammars (`validate-grammar.sh`) | pass |
| Native AOT: smoke tests, smoke tests of `Goodb.Language`, language server | published with 0 IL/AOT warnings, and they run |

These are the totals to compare the next ones with.

**Not run**: the benchmarks and the Rust checks of the Zed extension, which the verification does not have. The CI of a push has them. `Goodb.Spatial.PostgreSql.Tests` has no tests yet (its project says so), so it is not in the list.

**Reviewers**: not run, there is no change to review.

**Decisions**

- The first run of the verification failed in one check, the grammars: the tree-sitter CLI did not find a C compiler, and the lock that the failed compilation left made the next runs skip it. Both are corrected in the verification script, which is not in the repository. The grammars themselves were right.
- The light checks run next to the conformance suite. `Goodb.Migrations.FunctionalTests`, which builds projects, runs alone: next to it everything passed as well, but it saved about two minutes for a load that the tests that measure time should not have. This last order of the database suites was run by itself after the whole run, and it is green with the same totals.

**For the owner**: nothing.
