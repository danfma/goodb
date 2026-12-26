# The night of 2026-12-26: diary of the supervisor

## State

- `integration/night` is at `a9b8bf03`. In: `31-engine-order`, `41-database-prefix`.
- Draft pull request to `main`: #7. Its CI at `f8448b74` was red in one test of the language server that depended on time; corrected in `a9b8bf03`, whose CI has not been looked at yet: the next run does.
- Parked: nothing. Waiting for the owner: nothing.
- Before `041-policies` comes in: the points under "For 041" of `41-database-prefix`.
- In the own queue: `CommitAsync` on a connection that already fell.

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

## 31-engine-order: the migration engine in order before SQLite

**What came in**: the 14 commits of `fix/031-engine-order` after `0bd5cb23`, rebased over `8a520aae`, and three of the integration. Last commit: `f8448b74`. The 14 commits below them (`031-g2-on-create`) were left out: they are in `main` with other hashes, two of them with small differences.

All eight items of the brief are in. The integration added:

- `MigrationCheck.OfReplay` (from 039) is gone: it only added the rule of the history to a replay, which the replay now applies itself. The generator and the language server read `MigrationReplay.Run(...).Diagnostics`.
- What the branch brought in the old syntax was converted, and two calls in a test that `main` had gained were given the new port.
- **A defect of the base**: since 038 the generator of random migrations of the tests (`RandomMigrations`) still wrote the annotations of members and modules in front, so the parser refused those statements and they tried nothing of the replay. It writes them after now, and the suites that use it pass.

**Verification.** One full run on the code as it was before the last two edits (a blank line in a test, and one word of a message), everything green:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 731 (+9) |
| `Goodb.Migrations.Tests` | 305 (+1) |
| `Goodb.LanguageServer.Tests` | 80 |
| `Goodb.Parity.Tests` | 207 |
| `Goodb.SourceGeneration.Tests` | 3266 |
| `Goodb.Providers.ConformanceTests` | 1375 (+2) |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

After those two edits: both builds (0 warnings), format and CSharpier, all of `Goodb.Migrations.Tests` (305) and the 60 conformance tests of the script, the failures, the safety and the commands of migrations. The other suites were not run again on the final commit.

**Claims of the report tried**, by undoing the core of the fix: without the rule in the replay 8 of its 9 tests fail; with the binding of a reference ignored `BetweenMovesTests` fails (1 of 1); without the look at the connection in `RollbackAsync` 1 of its 2 tests fails, which is the one about the first failure.

**Not run**: the benchmarks, and a real pooler in transaction mode against the new texts.

**Reviewers**

- `architecture-reviewer`: approved with remarks, none blocks.
- `backend-reviewer`: refused twice, both times for blank lines around statements of several lines; no functional bug found. In the second round one line was missing, and it said that with it the verdict is approved. The line is in; a third round was not run.

**Decisions**

- The message of a file that lost the lock no longer says that the file gave it up before it names the pooler: behind a pooler that sent a person to edit a file with nothing wrong.
- `IReferenceTargets` is `IReferenceBindings`: a class `ReferenceTargets` of something else exists.

**For the owner to know**: `RollbackAsync` of the PostgreSQL provider no longer throws when an earlier call already met the fallen connection. A rollback that is the first to meet it still throws.

**Follow-ups**, to look at when the ports of the translation (`42-ports-for-sqlite`) come in, and before SQLite:

1. The database is chosen twice: a directory takes an `IChangeWriter`, and who applies it an `IMigrationDatabase`. With two databases, SQL written for one could be run with the lock and the history of the other. The prepared sequence should carry its database.
2. `SchemaState.Targets` is empty by default, and a state without it falls back to the name in silence: a parameter of the constructor, as `Identities`.
3. `IStatementExecution` runs statements and says what failures mean: two ports. `MigrationRefusal.Said` knows how the driver of PostgreSQL writes its messages, and belongs to the second.
4. `LockAsync` sends SQL before anything looks at the dialect of the session; only `HistoryOf` refuses another one. It was so before.
5. Small: `IHistoryRecords.ForgetAsync` takes a `string` where `MigrationName` exists; `RelationNames` speaks of kept entities, a concept of the replay.

`PostgreSqlSession.CommitAsync` hides a first failure in the same way (reproduced by the worker, not by this run): it is in the own queue.

## 41-database-prefix: `database::thing`, what exists in one database only

**What came in**: the 10 commits of `038-database-prefix` after `cd872917`, rebased over `f8448b74`, and five of the integration. Last commit: `a9b8bf03`. The 13 commits below them (the annotations after the type) were left out: they are in `main` with other hashes.

- One conflict of code, in `AnnotationReader.cs`: both sides added a method, and both stay. The pin of the Zed extension is the rebased commit that changed the grammars (`308a3897`), pushed together.
- Three test files that `main` had gained with `sql(postgres)` were converted with the converter.

**Corrected in the integration**

- Two tests of the tree-sitter corpus are about a carriage return alone. The branch had turned their carriage returns into line feeds, so they passed without trying it. The report does not mention it. They are back.
- `@postgres::` still being written took the name of the member on the next line for its own.
- `add` and `remove` of an annotation that does not exist, with a prefix, said a syntax error besides `ORM382`.
- A database without a dialect fails, instead of being read as SQLite.
- Spec 031 showed a notice of a skipped block that the tool never wrote. It shows the one that exists. (The report says that no such notice exists: it does, with another text, in `TranslatedDirectory`.)
- **CI**: `Typing_without_a_pause_is_answered_on_the_way` failed on the push of `f8448b74`. It typed 120 keys and wanted an answer within them, which a busy machine does not give. It types until there is an answer, for 20 seconds at most. It passes with 8 busy loops beside it, and fails when the server always cancels.

**Verification.** One full run at `e8d5afcb`, everything green:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 787 (+56) |
| `Goodb.Migrations.Tests` | 305 |
| `Goodb.LanguageServer.Tests` | 80 |
| `Goodb.Parity.Tests` | 210 (+3) |
| `Goodb.SourceGeneration.Tests` | 3284 (+18) |
| `Goodb.Providers.ConformanceTests` | 1375 |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

`git diff --check` names one line of the corpus: a blank body, whose spaces are what it tests.

The two commits after it change tests only (six blank lines, and the test of the CI). On the final commit: both builds (0 warnings), format, CSharpier, `Goodb.Language.Tests` (787) and `Goodb.LanguageServer.Tests` (80). The other suites were not run again.

**Claims of the report tried**, by undoing the core of the fix: without `database::sql` as the header of a block 11 of 36 tests fail; without the refusal of the prefix 17 of 22; without blanking the bodies in the converter 3 of 207.

**Not run**: the benchmarks, and an editor with the new grammars.

**Reviewers**

- `architecture-reviewer`: approved with remarks, none blocks. It read the branch before the last three commits.
- `backend-reviewer`: refused twice, for blank lines around statements of several lines, with no functional bug that blocks; approved in the third round.

**Decisions**

- `mysql::sql { … }` stays no header of a block, as the brief says. Its body is read as GoodbQL, so quotes or braces in it may give errors after `ORM380`.
- The remarks about narrow cases of the converter wait: it is a tool of the transition.

**For the owner**: nothing to decide. To know: `sql(postgres)` in a migration is an error now, and a file that the converter rewrites has another hash. `goodb migration lock`, which the messages name for that, is not a command yet (`31-h`).

**For 041**, when its branch comes in (all without effect today, for no annotation takes a prefix):

1. The catalog says whether an annotation takes a database, not which: `@sqlite::policy` would be accepted without effect. For security it has to be refused.
2. Nothing reads `Annotation.Database`. In `DeclarationAnnotations` an annotation without a branch of its own is taken for `@table`, a repetition is decided by the name alone (`@policy` beside `@postgres::policy`), and a removal ignores the prefix.
3. FR-017 of spec 028 allows a prefix only where the C# does not change. A policy that makes a call throw without the value of the tenant may change it: the two texts have to agree.
4. `DatabaseName` to `SqlDialects` is translated in `SqlBlockHeader`, in the namespace of the migrations; the schema needs it too.

**Follow-ups**

1. Converter: in a `.goql`, a row alias called `sql` before a `{` is taken for a block, and with an odd quote in it the rest of the file is not converted, in silence; `sql(postgres, mysql) { … }` has its body converted.
2. Half-converted `postgres::sql(postgres) { … }` gives two syntax errors in place of the new text; `@postgres::order_by` says unknown, not removed.
3. "Unknown annotation" is decided in two places (`ORM106` in `DeclarationAnnotations`, `ORM382` in `AnnotationReader`).
4. The test of the CI counts any message of the server as an answer: count the diagnostics alone.
