# Testing

Tests are TUnit on Microsoft.Testing.Platform, and each test project is a program. Docker has to run: PostgreSQL is a
real one, in a container (`tests/Goodb.Testing.PostgreSql`), and never a double.

```sh
dotnet test --solution Goodb.slnx                                              # everything
dotnet run --project tests/Goodb.Language.Tests                                # one project
dotnet run --project tests/Goodb.Language.Tests -- --treenode-filter "/*/*/FoldingTests/*"   # one class
```

## Which project

| What changed | Where its test is |
| --- | --- |
| Generated C# and SQL, an error of the build, most rules of the language | `tests/Goodb.SourceGeneration.Tests` |
| A unit that is still being written, the replay of migrations | `tests/Goodb.Language.Tests` |
| That build and editor agree | `tests/Goodb.Parity.Tests`, `tests/Goodb.LanguageServer.Tests` |
| What a statement does, on both databases | `tests/Goodb.Providers.ConformanceTests` |
| What only PostgreSQL does | `tests/Goodb.Provider.PostgreSql.Tests` |
| A project of one database (`GoodbDatabases`) | `tests/Goodb.PostgreSqlAlone.Tests` |
| Planning and files of migrations | `tests/Goodb.Migrations.Tests` |
| A migration that runs, the tool | `tests/Goodb.Migrations.FunctionalTests` |
| A feature as an application uses it | `tests/Goodb.FunctionalTests` |
| Trimming and AOT | `tests/Goodb.Aot.SmokeTests`, `tests/Goodb.Language.AotSmokeTests` |

## Versions of .NET and of Npgsql

The packages are for `net10.0` and are built against the lowest Npgsql that they take (`Directory.Packages.props`). The
tests run them on the newest of both, .NET 11 and Npgsql 11.0.0 (`tests/Directory.Build.props`), as CI does for every
change, so the programs of the tests are in the folder `net11.0` of their `bin`.

- What the driver or the runtime decides also has to hold on .NET 10 with Npgsql 9.0.3 and 10.0.4: how a batch, an
  error, a parameter or a type is read. `.github/workflows/older-versions.yml` runs that every night and before a
  release, and not on a pull request, which only compiles the AOT smoke test for .NET 10. So run it here when you
  change it:

  ```sh
  dotnet run --project tests/Goodb.Provider.PostgreSql.Tests -p:TestFramework=net10.0 -p:TestNpgsqlVersion=9.0.3
  ```

- Of the conformance tests it runs only the classes that `tooling/ci/driver-tests.txt` names. Add a new class there when
  the driver has a say in it. Nothing fails when it is forgotten.
- `-p:NpgsqlVersion=` builds the provider itself against another version, which no application has.

## The jobs of CI

A run of `.github/workflows/ci.yml` takes as long as `quick-checks`, the slowest of the jobs after it, and `ci`.

| Job | What it does |
| --- | --- |
| `already-green` | On `main` only: skips the rest when the same commit already passed |
| `quick-checks` | The version of Npgsql, the scripts of CI, the notes for agents and CSharpier. The jobs below wait for it |
| `build` | Builds the solution, lists every test, publishes the two AOT smoke tests and the language server and runs them, compiles the first for .NET 10, and runs a part of `Goodb.Migrations.FunctionalTests` |
| `lint` | `dotnet format`, on a Debug build of its own |
| `tooling` | The suites of Core, of parity and of the language server, the packages, the Zed extension, the grammars, the scripts of a release and the documentation site |
| `tests-migrations` | `Goodb.Migrations.Tests` and the other part of `Goodb.Migrations.FunctionalTests` |
| `tests-language` | `Goodb.Language.Tests` and `Goodb.SourceGeneration.Tests` |
| `conformance` | Four shards of the conformance tests. The first also has the other suites of PostgreSQL, `Goodb.FunctionalTests` and the smoke of the benchmarks |
| `ci` | Fails unless every job above succeeded and every test ran once. The rule of `main` asks for this one |

A new job goes in three places of `ci`: its `needs`, the `env` of its first step, and the list which that step reads. A
job that runs tests uploads its TRX files as `test-trx-<name>`, or `ci` says that they did not run.

## Rules

- A change of SQL is proven where it runs. The text of a statement in a generator test says nothing of what a database
  makes of it.
- A conformance test is one source for the two databases. Where they differ, the test says so (`ProviderHarness`), and
  does not leave one out.
- A container serves a whole assembly and each test has a database of its own, but roles belong to the server. Give a
  role a name that no other test has.
- `ProviderHarness.CreateAsync("postgres")` gives a copy of a database where the schema of the project was created once
  (`PostgresTemplate`), as creating it for each test took most of the time of the suite. A test of the creation itself
  (its locks, its log, a role, a failure) starts from `CreateEmptyAsync` or `PostgresDatabase.CreateAsync` and calls
  `EnsureCreatedAsync`.
- A copy has the owners, grants, policies and extensions of the template, and not what `ALTER DATABASE … SET` or
  `GRANT … ON DATABASE` said: a test that needs one says it on its own database.
- When a change of the language makes the schemas of the tests change, look at each edit: one that removes a constraint
  to make a test pass removes what the test was for.
- A new test project goes in `Goodb.slnx` and in a job of `.github/workflows/ci.yml`.
  `tooling/ci/verify-test-coverage.py` fails when a test was skipped, ran twice or did not run at all.
- CI divides the conformance tests in four, and those of `tests/Goodb.Migrations.FunctionalTests` in two, by the start
  of the name of the class. A group that is added or changed has to leave every class in exactly one.
- The groups are chosen so that the jobs take about the same time, so letters are not in order. The durations are in
  the TRX files, which only a run that failed keeps. At most nine long jobs run for a change.
- Test projects are not AOT (Testcontainers, Npgsql). What has to be AOT has a use in one of the two smoke tests, which
  CI publishes.
- The GoodbQL of the guides and of `llms.txt` is compiled by tests (`DocumentationExamplesTests`,
  `ExampleCompilationTests`). So are the samples in the tables of `llms.txt` (`LlmsTextTableTests`): a row needs its place
  in `LlmsTextPlaces`, and what follows a dash in a cell is a remark that no test reads. The blocks of C# of `llms.txt` are
  checked by hand.
- `CompletionAcceptanceTests`, `CompletionRepositoryTests` and `HoverRepositoryTests` judge a fixed number of places of the
  files of the repository, drawn with a fixed seed (`RepositoryDraw`). The first and the last judge each with only the
  files that it reaches (`ProjectReach`). A change of a `.goql` file changes what is drawn, so it may find an error that
  was there before. `.github/workflows/language-over-repository.yml` judges more every night, with
  `GOODB_ACCEPTED_SHARE` (a share of the places of the first) and `GOODB_ALL_CUTS=1` (all of the other two). Only then
  every project is asked whether `ProjectReach` leaves out a file that it needs, and the hovers read whole projects.
- The tests of `Goodb.Migrations.FunctionalTests` run at once, and all of them read what the build of the repository left in
  `bin`. A project of theirs refers to those assemblies. A test that has to build a project of the repository builds it
  into a folder of its own (`--artifacts-path`, or `ArtifactsPath` in the environment), or another one fails at random.
- What the completions offer and the check refuses is named, one by one, in `KnownRefusals` of
  `CompletionAcceptanceTests`, and where, by what is written on the line, in `KnownPlaces`. One that no longer happens
  fails, and so does the same refusal on another line of the file, which a pull request sees only when the line is drawn
  and the run of the night always. A correction takes its lines away from both.
- A test that only reads what a check says of the repository as it is takes it from `CheckedRepository`, which checks each
  project once for all of them.
- A test that something is fast compares growth with itself, and never a time with a limit.
- The pool of threads can stall for seconds while other tests of the assembly run, and an `await` then goes on late. A
  test of an order counts turns, and has a limit of some minutes only so that it ends (`SqliteLockTests.WriteTurns`).
  One that stops a call in the middle lets it go on from a thread of its own (`SqliteConcurrentCallTests`).
- A test of a stack runs in a process of its own that never optimises (`ColdNestingLimitTests`): the tests before it
  warm the generator up, and the frames of a method with a long `switch` are then up to ten times smaller than in a build.
