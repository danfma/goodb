# The night of 2026-12-26: diary of the supervisor

## State

- `integration/night` is at `06a5e18b`. In: `31-engine-order`, `41-database-prefix`, `10-sql-functions`, `41-semantic-tokens`, `42-ports-for-sqlite`, `20-sqlite-migrations`, `44-composite-references`, `45-shared-key-parts`.
- **To bring `main` up, use `integration/night-on-main` (`20a1f503`), not `integration/night`.** `main` was brought up to `102d3a2c` while 44 was being verified, and `integration/night` was gone with the pull request #7. I pushed 44 without noticing, over `7098e9a9`, so `integration/night` has the content of `102d3a2c` as another commit (`bb3a2891`) and is **no fast-forward of `main`**. The other branch has the same commits over `102d3a2c`, and is one. The two trees differ in one line: the hash that pins the grammar of Zed. See "The branch that was gone" under `45-shared-key-parts`.
- Draft pull request to `main`: #8, in the place of #7, which is merged. The CI of `7098e9a9` was green; that of `06a5e18b` is to be looked at by the next run.
- **Parked**: `43-definition-and-hover`, as `night/parked-43-definition-and-hover` (`95331a59`). The owner decided that it comes in; it has its brief in the own queue.
- `night/parked-44-composite-references` is in, and can be deleted.
- Before `041-policies` comes in: the points under "For 041" of `41-database-prefix` and of `10-sql-functions`.
- Before `031-h-commands` comes in: the points for it under `42-ports-for-sqlite` and `20-sqlite-migrations`.
- In the own queue: `CommitAsync` on a connection that already fell; a key whose shared part is not that of the row is an error (it waited for 45, which is in).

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

## 10-sql-functions: functions of the database (042)

**What came in**: the 4 commits of `042-functions`, rebased over `a9b8bf03`, and four of the integration. Last commit: `17a1d25e`.

- Conflicts: the numbers of the diagnostics (both sides stay) and the two generated parsers, generated again with tree-sitter 0.25.10 from the merged grammars. The pin of the Zed extension is the rebased commit that changed them (`a5928ebc`), pushed together.
- The branch had types of its own for the names of the databases. They are gone: `DatabaseName`, of 038, serves both. A word that is no database before `::"name"` is `ORM380`, as elsewhere, and no longer `ORM370`.
- One example of the guide still had `sql(postgres)`.

**Defects corrected in the integration**, each with a test (the report mentions none of them). The tests were seen to fail before the fix, except that of the last item, written together with it:

- A query without `from` that called a function whose declaration was refused brought the generator down; other units over such a call were generated without the value.
- The row of an `insert`, `update` or `delete` could take the name of a function (`ORM064` now, as in a query).
- `List<String?>` as a parameter lost its `?` in silence; it is refused.
- An `alias` inside of a collection parameter (`List<Label>`) was refused; it is read.
- U+2028 and U+2029 in the name are refused: they end a line of C#.
- After one refusal, wrong types in the same declaration were not reported.
- In a migration, a call as the value of existing rows was answered with a text about `@default`.

Added: a conformance test in which one value of every type reaches, on PostgreSQL, the function overloaded for its type.

**Verification**

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 789 (+2) |
| `Goodb.Migrations.Tests` | 305 |
| `Goodb.LanguageServer.Tests` | 80 |
| `Goodb.Parity.Tests` | 217 (+7) |
| `Goodb.SourceGeneration.Tests` | 3353 (+69) |
| `Goodb.Providers.ConformanceTests` | 1384 (+9) |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier | clean |

Those are of the final commit. `Goodb.Migrations.FunctionalTests` (53), the grammars, the packages and the three Native AOT publications with their smoke tests (0 IL/AOT warnings) passed in a full run one commit earlier; the last commit changes how the type of a parameter of a function is read, and tests. They were not run again.

**Claims of the report tried**, by undoing the core together: the quoting of the name, the cast of a column and the refusal of a database without a name. Exactly the 3 tests about them failed, of 9.

**Not run**: the benchmarks, and an editor with the new grammars.

**Reviewers**

- `architecture-reviewer`: approved with remarks, then approved. It did not read the last commit.
- `backend-reviewer`: refused twice, for the defects above; approved with one remark of preference in the third round.

**Decisions**

- `INativeFunctionCatalog` and `NativeFunctionSignature` are removed from `Goodb.Abstractions`, as the worker chose: nothing used them. They were public.
- In a query over rows the database decides how often it calls a function. Seen: with a `let` read twice, the next number of a sequence was one for all rows on PostgreSQL and one for each row on SQLite. The guide says so, and nothing was changed in the SQL.

**For the owner**: nothing to decide. To know: the two public types above are gone, and `app::now()` is now a call of a function of the module `app` (`ORM372`, or `ORM374` in a definition) and no longer `ORM065`.

**For 041**: a call is not for `@policy`, and 042 only says it in its spec. `@policy` has to refuse it when it comes in.

**Follow-ups**

1. A database without a name for a function is refused by a guard that each emitter writes, while the SQL for it is rendered with the name of another database. All five places have the guard; one place should write it, or that text should not exist.
2. `FunctionExpression` is both `std::now()` and a function of the database; a query without `from` is a query with an empty alias. Each deserves a model of its own.
3. `DatabaseCallExpr` carries the whole declaration, with its place in the file, into the SQL model. "A function of the module has it" is asked in three places. `FunctionSyntax` fills lists that it is given.
4. A module that declares only functions gets no `create module`, and `migration create` writes nothing for it, by the report. It has no table, so nothing is missing; but the test that compares outlines of schemas says `lacks module`.
5. From the report, not reproduced here: `NestingLimitTests` overflows the stack in Debug, on `main` too. Release passes.

## 41-semantic-tokens: what each name is, and its color (039, second slice)

**What came in**: the 8 commits of `039-names` after `8e10ba9d`, rebased over `17a1d25e`, and three of the integration. Last commit: `d3adf6e4`. What stood below them is in `main` with other hashes.

- Conflicts, in seven files: both sides stay. The check that an edit came meanwhile, which `main` had gained, stands between the analysis and what is shown.
- No grammar and no query changed, so the pin of the Zed extension stays.

**Corrected in the integration**

- The index did not know what the base had gained: the members in a `@check` after the type, and the functions of the database (declaration, parameters, types, calls). The test of the branch over every `.goql` said so. A function has the token `function`; the module or the database before a `::` has none and keeps the color of the queries.
- By reading: the name of a function written as the type of a member would have thrown in the analysis of the project. It has a test now, which was not run before the fix.
- **Found by both reviewers**: a name used again after a subquery was taken for the one of that subquery, with the wrong color or the wrong declaration, in valid files. The parser asks the names in scope now.
- An alias refused because an entity has its name was indexed as the alias.
- A test about positions after a character of four bytes would have lost its point with the new syntax: the names stand after it again.
- The example in the guide of Zed was refused by the language. It is another one.
- `measure.py` did not run to its end since 038 (it looked for `@primary ` with a space).

**Verification.** One full run at `947493d0`, everything green:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 806 (+17) |
| `Goodb.Migrations.Tests` | 305 |
| `Goodb.LanguageServer.Tests` | 101 (+21), with the comparison of colors |
| `Goodb.Parity.Tests` | 217 |
| `Goodb.SourceGeneration.Tests` | 3353 |
| `Goodb.Providers.ConformanceTests` | 1384 |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

The one commit after it changes a word of `measure.py`, which ran after that.

**Measured** (AOT, `linux-arm64`): 8,102,568 bytes, 199,648 more than before the branch; `initialize` 5 ms; tokens of the largest conformance file 2.2 ms, of 1,000 entities 2.5 ms (medians). An edit of the conformance project until its problem: 100 ms with the branch and 102 to 103 ms before it, medians of 60, taking turns. **The limit of 100 ms of the spec is reached or passed on this machine, with the branch and without it** (`measure.py` says 103 ms and fails).

**Claims of the report tried**, by undoing the core together: the isolation of a follower that fails, the request to refresh without `params`, the refusal when the document changed, the color of a lambda parameter where it is declared. The tests of each failed (5 of 101).

**Not run**: Zed, so no color was seen on a screen; the benchmarks; the time and allocation of the generator, and its output byte by byte (its snapshots pass).

**Reviewers**

- `architecture-reviewer`: refused, for the two wrong resolutions above; approved with remarks in the second round.
- `backend-reviewer`: refused, for the first of them and blank lines; approved in the second round. In its random changes of files, no exception came from the index and no diagnostic changed.

**Decisions**: what the two reviewers asked for the next slice was not done here, because `039-definition` stands on this code.

**For the owner**: nothing to decide. To know: Zed uses these colors only with `"semantic_tokens": "combined"` for GoodbQL (`docs/guides/language-server-zed.md`).

**For 43** (definition and hover):

1. A question gets its own document alone. A definition in a closed file needs the address and the text of that file.
2. The index has no type of a value. It should be said where `UnitScope` resolves it, not inferred again.
3. The branch has its own copy of `ParserNames`, `DeclaredTypes` and `TokenLegend` from before these corrections: keep those of here.
4. A function of the database, and the module before a call, need a definition and a hover too.

**Follow-ups**

1. The limit of an edit: 54 files now, where 52 were measured. Make it faster, or set the limit by the machine.
2. `NameIndex` collects and is read: two types. `ParserNames` belongs to `Parsing`.
3. `NamesInScope.IsRow` and `IsLet` allocate a closure in each call, in the build too. Not measured.
4. While somebody types without a pause, a request about another document waits. After an analysis that failed as a whole, tokens answered with `null` are not asked to refresh. Neither was reproduced.

## 42-ports-for-sqlite: the translation of migrations stops knowing PostgreSQL

**What came in**: the 3 commits of `fix/031-translation-ports` after `8e02e4fc`, rebased over `d3adf6e4`, and two of the integration. Last commit: `3a963244`. What stood below them is in since `31-engine-order`.

- Two conflicts, both in tests: calls written on both sides, and one block that was still `sql(postgres)`.

**Changed in the integration**

- A replay stopped at any diagnostic. With a warning, the migrations after it would have had no SQL and `apply` would have recorded them. **No warning reaches a replay today**: the forms of `@check` that change case, the one candidate found, were tried and all are errors. It stops on errors only now, and the new predicate of the branch (`IsErrorBesidesTodo`) needs that to be right.
- The text about the unit of a `declare` said the opposite of the code.
- `plan.md` of spec 031 says what the ports still lack for SQLite (below).

**The SQL for PostgreSQL is the same**, measured here and not only by the worker: 400 chains of `create` over random schemas and 400 random paths of migrations were prepared with the code before the branch and with that of `a2e39d64`. The statements, what they drop, the schemas, the notes and the refusals are identical (5.4 MB of text, one hash). `3a963244` came after that measurement.

**Verification** of `3a963244`, everything green in one run:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 808 (+2) |
| `Goodb.Migrations.Tests` | 317 (+12) |
| `Goodb.LanguageServer.Tests` | 101 |
| `Goodb.Parity.Tests` | 217 |
| `Goodb.SourceGeneration.Tests` | 3353 |
| `Goodb.Providers.ConformanceTests` | 1385 (+1), with 400 random chains |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

**Claims of the report tried**, by undoing the core: with the tables born as PostgreSQL keeps them, and a `declare` that ends as it began, 4 of the 6 tests of the ports fail; with drift told whatever keeps `create` from writing, 2 of the 5 tests of drift fail.

**Not run**: the benchmarks; the 2,000 chains from seed 30000000 that the report ran.

**Reviewers**

- `architecture-reviewer`: approved with remarks, none blocks. It did not read the last commit.
- `backend-reviewer`: refused, for the replay above and a blank line; approved with remarks in the second round.

**Decisions**

- What the ports lack for SQLite is written in the plan and not built: only the adapter shows the right form, and SQLite waited for this branch.
- `status` over a directory with a `todo`, or a project with an error, tells no drift and says why, as the brief asked ("under the same conditions as `create`"). Before, a `todo` still showed drift.

**For the owner**: nothing to decide.

**For `031-i-sqlite`** (in `plan.md`, "What SQLite still needs"), the gravest first:

1. The tables before and after each unit do not reach what runs, nor do they say which column became which or what existing rows get. A rebuild that copies rows without that can lose them.
2. `MigrationRun` begins its transaction before it prepares the session: on SQLite, switching the foreign keys off there does nothing.
3. The database is still chosen twice, in `MigrationApplier` and `MigrationScript`: SQL prepared for one could run on the other.
4. A key to a table that a later statement creates is lost until then, and would be a rebuild.
5. A migration that only `script` refuses cannot be said.

**For `031-h-commands`**: `Standing` is `UpToDate` also for what was not looked at. `status --check` has to end with 1 then, by `IsDriftLookedAt`.

**Follow-ups**

1. `MigrationFile.IsValid` counts warnings too: a warning of the parser would give an empty replay without an error. The parser has none today.
2. From the follow-ups of `31-engine-order`: 1 is 3 above; 2 to 5 stand as they were.

## 43-definition-and-hover: go to definition and hover (039, third slice)

**Parked, not in `integration/night`**: `night/parked-43-definition-and-hover`, last commit `95331a59`, linear, directly over `3a963244`. It has the 20 commits of `039-definition` that were new, rebased, and five of the integration.

**Why.** `backend-reviewer` refused it in four rounds, and a branch still refused after three is parked. No round found a defect of behaviour that blocks:

| Round | Commit | What blocked |
| --- | --- | --- |
| 1 | `efeb2940` | one blank line |
| 2 | `d07e452f` | four declarations without `var` |
| 3 | `20411a80` | two more of those and blank lines, in a test |
| 4 | `d81bb8d0` | three blank lines in a test, one `foreach` with its type written |

Each round found lines that the one before had not named. `95331a59` corrects those of the fourth, and **no reviewer has read it**. No other task of the table stands on this branch, so nothing waits for it.

**Changed in the integration**

- The base had gained the functions of the database and queries without `from`: a call and the module before it go to the declaration, a hover shows it, and such a query has its signature from `UnitSignature`, which its emitter uses too. The points "For 43" of `41-semantic-tokens` are answered.
- A project that failed with none of its documents open was forgotten until one was opened.
- A document whose project failed, and whose project file is then gone without a word of the client, had no problems, tokens nor hovers for a round.
- A folder that the client writes with a last `/` was not taken for the folder of its own project.
- What a reference means by a name, and the type of a `with`, were derived twice.

**Verification**, everything green in one run at `d81bb8d0`:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 841 (+33) |
| `Goodb.Migrations.Tests` | 317 |
| `Goodb.LanguageServer.Tests` | 157 (+56) |
| `Goodb.Parity.Tests` | 217 |
| `Goodb.SourceGeneration.Tests` | 3354 (+1) |
| `Goodb.Providers.ConformanceTests` | 1385 |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

At `95331a59` (one `foreach` of the server and three blank lines) only these ran again, green: both builds, the 157 tests of the server, format, CSharpier, the AOT publication of the server and its smoke test.

**Claims of the report tried**, by undoing the core of six together: 8 tests failed (relative patterns, folders that cannot be listed, names with accents or in another case, the end with the client, the columns of a hover). The two last corrections of the integration were tried without the fix too: their tests fail.

**Measured** at `efeb2940` (AOT, `linux-arm64`, medians): 8,301,344 bytes, 198,744 more than before the branch; `initialize` 4.6 ms; a definition 0.2 ms; a hover 0.5 to 2.9 ms, the worst of 20 11.1 ms (the limit is 20). An edit until its problem, 40 of each taking turns with other work on the machine: an entity 101 ms (104 before the branch), a unit 107 ms (100 before). **The limit of 100 ms is passed, as it was before.** Whether the 7 ms of the unit are of the branch or noise is not known.

**Not run**: Zed; macOS and Windows; the benchmarks; the CI on x64, since the branch is in no pull request.

**Reviewers**: `architecture-reviewer` approved with remarks, and approved `efeb2940`; it did not read what came after. `backend-reviewer`: above. Its 8,737 random changes of files gave no exception.

**Decisions**

- Parked by the rule, though what was left is style: the rule makes no exception for it.
- No brief was put in the own queue to try again: that would only start the count of rounds anew.
- From round 1 on, the packages and AOT were verified in a second worktree beside the suite of migrations, with the same checks.

**For the owner**: to bring it in, while `integration/night` is still at `3a963244`: `git push origin origin/night/parked-43-definition-and-hover:integration/night`, a fast-forward. Once other branches are in, it has to be rebased and verified again.

**Follow-ups**

1. The limit of an edit, as in `41-semantic-tokens`; measure the unit again on a quiet machine.
2. A closed project that always fails is loaded again at each diagnosis, and its failure logged each time.
3. `WrittenDeclaration` has the rules of comments and strings of the `Lexer` a second time.
4. `NameIndex` keeps a type or a signature in one string; `UnitSignature` makes `Units` and `Query`/`Command` depend on each other.
5. `DiskSight.Sees` reads as a question and registers watchers. "Is below this folder" is written in five places.
6. Reported by the worker, not reproduced here: long chains of `alias`, `extending` or `let` take quadratic time (134 s for 100,000 aliases); `Goodb.Spatial.PostgreSql.Tests` has no tests.

## 44-composite-references: references to an entity with a composite key (040)

**Parked, not in `integration/night`**: `night/parked-44-composite-references`, last commit `b5c21b4e`, linear, directly over `3a963244`. It has the commits of `040-composite-references`, rebased (`da0499df` was in the base already), and eight of the integration.

**Why.** `backend-reviewer` refused it in its fourth run, which is the third after a correction, and the limit is three. Unlike `43`, what it found was behaviour, not style:

| Run | Commit | Verdict | What blocked |
| --- | --- | --- | --- |
| 1 | `dcdc1c05` | refused | a query without `from` gave a key parameter no type; `alter` to the columns of another composite key needed no `declare`; a part of a key named as the key type did not compile; style |
| 2 | `48f9b4ef` | approved with remarks | nothing |
| 3 | `db06a837` | refused | a value, or a reference to a key of one column, altered to a composite key that a later statement of the file creates needed no `declare` |
| 4 | `95c72647` | refused | the same, when the member is altered twice, or restored from a value |

`b5c21b4e` corrects run 4 (10 new cases in `NarrowingTests`), and **no reviewer has read it**.

**`45-shared-key-parts` stands on this branch, and `46` on that one.** They can go on over the parked branch, but cannot come in before it.

**Corrected in the integration**

- The three points of run 1, and those of runs 3 and 4.
- `create` over a kept entity whose reference is composite wrote a `drop` as advice where a `restore` was right. Then, found by the second architecture review: once a kept key went through an entity that was dropped or had lost its key, **every `create` of the project threw**.
- A part of a key is followed by the entity it is bound to. By name, an entity that took the name of another gave it its key.
- A new entity with the name of a dropped one is not taken for it in the key of a kept entity.
- The names of the parts of a key in columns that hold them are in the index of names.

**Verification** of `b5c21b4e`, everything green in one run:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 835 (+27) |
| `Goodb.Migrations.Tests` | 321 (+4) |
| `Goodb.LanguageServer.Tests` | 101 |
| `Goodb.Parity.Tests` | 221 (+4) |
| `Goodb.SourceGeneration.Tests` | 3349 (-4: the worker rewrote the tests of composite keys) |
| `Goodb.Providers.ConformanceTests` | 1415 (+30) |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

**Claims of the report tried**

- By undoing the core of four: joins and collections by the first column alone, a held part found by its name, no all-or-none check: 10 of 29 conformance tests fail; the names of held parts left out: the sweep of names fails.
- The generated code of the functional tests, parity and benchmarks, which have no composite key, is identical to that of the base (before the corrections of the reviews).
- 34 migrations over rows, tried by hand: right, or refused.

**Not run**: the benchmarks; the CI on x64, since the branch is in no pull request.

**Reviewers**: `architecture-reviewer` refused twice (the two defects of `create`) and approved `db06a837`; it did not read what came after. `backend-reviewer`: above.

**Decisions**

- Parked by the rule. The defects of run 4 were corrected all the same, because two tasks stand on the branch.
- No brief in the own queue to try again, as for `43`: it would only start the count of rounds anew.

**For the owner**

1. Bring it in, or not. What no reviewer read is one commit of the replay, `b5c21b4e`. `integration/night` can take the branch as a fast-forward while it stays at `3a963244`.
2. An entity with `@primary(a, b)` that nothing refers to has other C# now: a key type, `Equals` and `GetHashCode`. The brief asks for it (item 4), but it changes the code of who has one.
3. `order:` and `key:` through a reference are refused (`ORM176`, `ORM178`), and `= value` for existing rows of a composite reference too (`ORM342`). `ORM343`, an entity with the name of a key type, was not in the brief.
4. Columns that were kept do not follow the rename of a part of the key: `restore` asks for the old name, or `create` writes a `declare`.

**For `45-shared-key-parts`**

1. A shared column is of several members. `ColumnNameRules` refuses that (`ORM013`); `TableLowering`, `EntityColumns` and `EntityEmitter` would write it twice; `ColumnDef.Member` and `PhysicalColumn.Member` hold one.
2. `PhysicalLowering.PartsOf` makes a dictionary by column, and throws when two references share one.
3. The all-or-none check may only cover the columns of the reference alone. A `drop` or a `keep` of the reference may not take the column of the owner. An assignment writes all the columns today.
4. A reference to a `@unique`: `KeyColumns`, `CompositeValue`, `EntityKeyProperties` and `OrphanQuery` all suppose the primary key, and one key for each entity.
5. "Is the member held by the same columns?" is answered in `EntityAlteration.RefuseOtherKey` and in `ColumnAlteration`. Give it one owner before it learns of shared parts.

**Follow-ups**

1. `create` advises `alter entity X { drop member; }` for a kept reference to a dropped entity. When the member is part of the key of X, the replay refuses that without a `declare`. It was so before.
2. The narrowing of a value altered to a later entity with a key of one column is not checked. It was so before.
3. For SQLite: the pairing of parts lives in `Translation/PostgreSql/ColumnComparison.cs` and has to move up; the query of orphans is written twice (`OrphanQuery`, `OrphanedRows`).
4. `KeylessTargetRule` asks `HasIdentity` for a target of the project, and the whole key for one of the replay.
5. `UnitScope` has some 1,280 lines: what follows a path into a key can leave it. `MemberShape.Parts` is empty for a member of one column.

## 20-sqlite-migrations: the migrations of spec 031 on SQLite (piece I)

**What came in**: the 12 commits of `031-i-sqlite`, which already stood on `3a963244` (no rebase, no conflict), and five of the integration. Last commit: `7098e9a9`.

SQL of each change, `apply`, `status`, `script`, `baseline` and `mark` on SQLite, as a library. In place where an `ALTER TABLE` gives the table, and a guarded rebuild where none does. `SqliteMigrationDdl` stays beside it until H. No command uses the new engine yet.

**Defects found in the integration, all corrected with a test**

- `keep` of a reference whose key was made by hand with `ON DELETE CASCADE` was recorded as applied, and the key stayed: a later delete would still have taken the rows. It is refused now (`ORM249`), as `remove constraint` is.
- A script dropped the first constraint of a name. A reference that was renamed keeps the name of its key, so with a new one of the old name the script could drop the key of the other. A `NOT NULL` with the name of a check was the same. The script looks before and after each drop now, and stops.
- Rows without a parent were compared by a count, so one that was mended hid another that was orphaned, in `apply` and in the script. Each row is told apart now.
- A `sql` block with a temporary table that counts up made a rebuild forget the highest number of a `@generated` key, so a number that had been used was given again.
- A table with columns named `rowid`, `_rowid_` and `oid` lost the number of its rows without a word. It is refused.
- A script failed at the removal of a `@regex`, which SQLite never had. Names with letters that are not ASCII passed the guard for views of the script.

Also: the refusals that are of the language are written once for both databases (`UnwritableChange`), and the spec and the plan say what SQLite refuses and what the ports still leave.

**Verification** of `7098e9a9`, everything green in one run:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 808 |
| `Goodb.Migrations.Tests` | 317 |
| `Goodb.LanguageServer.Tests` | 101 |
| `Goodb.Parity.Tests` | 217 |
| `Goodb.SourceGeneration.Tests` | 3353 |
| `Goodb.Providers.ConformanceTests` | 1500 (+115) |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

An earlier run, on the head of the worker, failed four tests of `Goodb.Parity.Tests`: directories that the build of the parked `44` had left in the output of the tests, not the code. They were removed, and that run was stopped.

**The rebuild attacked with rows**, in 23 cases outside the suite (run at `61054216`, before the last commit): values of the wrong type, blobs, texts with a zero byte, the ends of `Long`, negative row numbers, exchanged and reused names, triggers, a taken name for the new table. No row or value was lost; a type that widens to `Decimal` is stored as text, as it should. Seven cancellations at different moments of a rebuild of 59,903 rows left the database as it was. Two cases, entities that exchange names and `remove constraint` of the key of a reference, were refused by the language and tried nothing.

**Claims tried by undoing the core**: with four guards of the worker off (views and triggers, what a dropped constraint took, foreign keys off, the refusal when they are on), 34 of 114 tests fail. With those of the integration off, 10 of 114 fail; the refusal for the names of the row number, `@regex` and the ASCII names were not tried so.

**Not run**: a script in the `sqlite3` shell (this machine has none; the tests run scripts through the library, up to the first failure); the benchmarks; a comparison of the SQL for PostgreSQL before and after, which `architecture-reviewer` found unchanged by reading.

**Reviewers**

- `backend-reviewer`: refused twice (the guards above and blank lines; then the `NOT NULL` of a script and tables `WITHOUT ROWID`), approved `7098e9a9` in the third round.
- `architecture-reviewer`: approved with remarks twice, at `d1d14bdd` and `61054216`. It did not read the last commit, which takes up its remarks.

**Decisions**

- A foreign key to a table that is not there refuses every migration in a transaction, also when it was there before. In doubt, refuse; the spec says so.
- An old row without a parent counts as new when its table, column or parent is renamed, and always in a table `WITHOUT ROWID`.
- A lock file that is deleted during a run is not noticed. Written in the spec, not solved.

**For the owner**

1. The first two decisions make it harder to take over a SQLite database that already has broken references: they have to be mended first.
2. A migration whose transaction cannot begin is a refusal (`ORM251`) with the list of what was applied before it, where it was an exception. On PostgreSQL too. No test of its own.

**For `031-h-commands`**

1. `MigrationApplier` and `MigrationScript` still take the database apart from the migrations that were prepared for one. The commands have to give both from the same place.
2. A run leaves a file `<database>.goodb-lock` beside the database: the guides should say so.

**Follow-ups**

1. The guard for views of a script looks for the name as text: a table `user` is refused for a view that says `user_id`. It is the safe side.
2. The guard for checks of a script counts text, comments among it. The reviewer is not sure that one written by hand could pass it.
3. With a composite key the rebuild takes the old name of the referred column from the primary key, and refuses without need: to be looked at with `44`. `ColumnPair` is in `Translation` now, which is what `44` asks for in its follow-up 3.
4. `SqliteRebuild` and `SqliteTableDefinition` have some 400 lines, `SqliteChain` and `SqliteChainWriter` of the tests some 550. Names of tables and columns of SQLite are `string`: a `SqliteName` would hold how they are compared.
5. `RowsThatRefuse` asks for a SQLSTATE, which SQLite does not have; what a `declare` drops is named as PostgreSQL names it; `TranslatedUnit` holds tables that only tests read.
6. The worker saw `SqliteLockTests.Write_waits_for_a_session_that_is_reading` fail on a loaded machine. It passed here.

## 44-composite-references, brought in

**What came in**: the parked branch, rebased over `7098e9a9` (18 commits), and two of the integration. Last commit: `33fe0db6`. The section above, of the parked branch, stays for what it says of the work itself.

**New here**

- The SQLite migrations came in between, and took a foreign key for one column. They take references to composite keys now (`47099c9e`): in place, in a rebuild, in the script, and in the search of rows without a parent.
- What `backend-reviewer` found in that: when the target exchanged or passed on the names of its columns in the same change in which a table was rebuilt, the pairs of the key were crossed. Corrected in `33fe0db6`.

**Verification** of `33fe0db6`, everything green in one run: build 0 warnings; Core 20, Language 835, Migrations 321, LanguageServer 101, Parity 221, SourceGeneration 3349, Conformance 1546, Functional 21, Migrations.Functional 53, Provider.PostgreSql 15; format, CSharpier, grammars, packages; three Native AOT publications with 0 warnings and their smoke tests.

**Claims tried**, by undoing the core: the names of the moment in the keys of SQLite, 2 tests fail; the key told by all its columns, 2 fail. With the guard `UnwritableChange.OfTheMembers` off, **no test of Migrations or of composite references fails**: the replay refuses those cases before it. No test holds that guard alone.

**Reviewers**: `architecture-reviewer` approved with remarks; `backend-reviewer` refused once (the crossed pairs) and approved `33fe0db6`. The commit that no reviewer had read is read.

**Follow-up**: the loop of `SqliteEvolution.KeysOf` that keeps a key without a target in the schema can be switched off and all 230 tests of SQLite pass. It is either dead or has no test.

## 45-shared-key-parts: a reference that shares members of its owner (040)

**What came in**: the commits of `040-shared-parts`, rebased, and the corrections of the integration. Last commit: `06a5e18b`, which pins the migration grammar to `1ed9e6ae`.

`student: Student(tenant_id: tenant_id)` gives `FOREIGN KEY (tenant_id, student_id) REFERENCES student (tenant_id, id)`, on both databases, in schemas, queries, writes, migrations and grammars. The branch only had migrations for PostgreSQL; SQLite has them now.

**Defects found in the integration, all corrected with a test**

- **`keep entity` lost the values** of a reference that shares every part of a composite key but one: the column was dropped and another made. The same with `restore entity` over a part of the key that was renamed meanwhile.
- **A foreign key could lose the tenant in silence**: when the shared part is a reference, and the target made it optional or pointed it at another entity, the reference was not judged again.
- `keep entity` made a `@unique` over the reference smaller, so that rows that were right could be refused.
- `create` wrote migrations that were refused: the `@unique` of the target taken away before what refers to it is kept; and an entity restored before the `declare` that gives its target the right key (this one was in 44 already).
- To share a part of the primary key, or no longer, outside `declare` was only refused by `apply`. The build refuses it now.
- The names inside the parentheses were not in the index of names.

**Verification** of `06a5e18b`, everything green in one run:

| Check | Result |
| --- | --- |
| Build, Debug and Release | 0 warnings |
| `Goodb.Core.Tests` | 20 |
| `Goodb.Language.Tests` | 845 |
| `Goodb.Migrations.Tests` | 321 |
| `Goodb.LanguageServer.Tests` | 101 |
| `Goodb.Parity.Tests` | 226 |
| `Goodb.SourceGeneration.Tests` | 3396 |
| `Goodb.Providers.ConformanceTests` | 1596 |
| `Goodb.FunctionalTests` | 21 |
| `Goodb.Migrations.FunctionalTests` | 53 |
| `Goodb.Provider.PostgreSql.Tests` | 15 |
| `dotnet format`, CSharpier, grammars, packages | pass |
| Native AOT: three publications and their smoke tests | 0 IL/AOT warnings, they run |

**Claims tried**, by undoing the core, of 46 tests: shared parts ignored, 27 fail; the shared column of an absent reference read without its guard, 2 fail; the rules of shared parts asked of an entity that is being kept, 3 fail.

**Random migrations**, with a probe that is not in the repository: sequences of `keep`, `restore`, renames on both sides, `@unique` removed and added, types widened, and sharing changed, over four shapes of shared references with rows. 1698 applied on SQLite and 174 on PostgreSQL: no value lost, and no difference from a schema created anew where nothing was left kept. The same probe over the code before the last correction found 3 losses in 554. It does not cover shared parts that are references.

**Reviewers**: `architecture-reviewer` refused twice and approved `aec16445`; `backend-reviewer` refused twice and approved it too. Every refusal was for behaviour, and each was real. Neither read the last commit, which is the pin.

**The branch that was gone**

`git fetch` without `--prune` kept `origin/integration/night` at `7098e9a9` after it was deleted, so I took the push of 44 for a fast-forward, and it made the branch again without `102d3a2c`. To put that right would have needed a forced push or a deletion, which are not mine to do. So:

1. `102d3a2c` was copied to `integration/night` (`bb3a2891`), which now lacks nothing of `main`.
2. `integration/night-on-main` has the same commits in one line over `102d3a2c`. The full verification ran on `06a5e18b`; this branch was compared with it, and not verified by itself.
3. A run has to begin with `git fetch --prune`.

**For the owner**

1. `main` is to be brought up from `integration/night-on-main`. After that, `integration/night` is better started anew from `main`.
2. Of the decisions of the worker, those to look at: the shared columns of an absent optional reference are read as null through it; an optional part of the target is not shared; the member of the owner may be neither optional, `@generated` nor `@concurrency`; what is outside the primary key needs a `@unique` over exactly the key and it (`ORM352` says which).
3. `e.student = key` still ignores the shared parts of `key`. Your decision on it is in the own queue.

**Not run**: the benchmarks; the Zed extension in an editor; the CI on x64 of what came in now.

**Follow-ups**

1. The cost of keys chained through shared references grows exponentially: 0.35 s at 8 levels, 4.5 s at 12, 54 s at 16 (measured by the worker's reviewer).
2. A shared part that is a reference and part of the primary key, changed on both sides in one file, is accepted by the replay. The architecture reviewer expects `apply` to refuse it, without loss; nobody tried.
3. A statement that names a shared part which is no longer there, followed by `keep entity` in the same file, is refused by `apply` only.
4. No test holds `UnwritableChange.OfTheMembers` alone, nor the line of `ForeignKeysInDatabase` that makes the key again when a shared member changes its type (`SharedMembers`).
5. `LanguageMigrations.KeptThings` of the tests reads the first column of a kept reference only.
6. When a member of the target is dropped, `ORM350` points at the migration that created the reference.
7. Style: `SharedReference.Resolve` and `HoldReference` are long; `KeptColumn.Held` is a list where the other collections are `EquatableArray`; a comment about `.Own()` stayed in `KeptColumns.OfReference`; the parentheses of a reference are read by `CollectionOptionsReader`.
