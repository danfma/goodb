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
| A project with `GoodbDatabase` | `tests/Goodb.PostgreSqlAlone.Tests` |
| Planning and files of migrations | `tests/Goodb.Migrations.Tests` |
| A migration that runs, the tool | `tests/Goodb.Migrations.FunctionalTests` |
| A feature as an application uses it | `tests/Goodb.FunctionalTests` |
| Trimming and AOT | `tests/Goodb.Aot.SmokeTests`, `tests/Goodb.Language.AotSmokeTests` |

## Rules

- A change of SQL is proven where it runs. The text of a statement in a generator test says nothing of what a database
  makes of it.
- A conformance test is one source for the two databases. Where they differ, the test says so (`ProviderHarness`), and
  does not leave one out.
- A container serves a whole assembly and each test has a database of its own, but roles belong to the server. Give a
  role a name that no other test has.
- When a change of the language makes the schemas of the tests change, look at each edit: one that removes a constraint
  to make a test pass removes what the test was for.
- A new test project goes in `Goodb.slnx` and in a job of `.github/workflows/ci.yml`.
  `tooling/ci/verify-test-coverage.py` fails when a test was skipped, ran twice or did not run at all.
- Test projects are not AOT (Testcontainers, Npgsql). What has to be AOT has a use in one of the two smoke tests, which
  CI publishes.
- Npgsql has several supported versions, and CI runs them. `-p:NpgsqlVersion=<version>` chooses one here; what reads
  batches or errors is worth running on each.
- The GoodbQL of the guides and of `llms.txt` is compiled by tests (`DocumentationExamplesTests`,
  `ExampleCompilationTests`). The C# of `llms.txt` and its table of mistakes are checked by hand.
- A test that something is fast compares growth with itself, and never a time with a limit.
