# Quickstart: Showcase Samples

How to run and read the functional-test / demonstration project once implemented.

## Prerequisites

- .NET 10 SDK (per `global.json`).
- **A running Docker daemon** — `Dormant.FunctionalTests` provisions ephemeral PostgreSQL via
  Testcontainers. (The `Quickstart` console under `samples/` does **not** need Docker; it defaults to
  in-memory SQLite.)

## Run everything (CI-equivalent)

```bash
dotnet build Dormant.slnx -c Release
dotnet test --solution Dormant.slnx -c Release --no-build
```

## Run only the functional-test project

```bash
dotnet test tests/Dormant.FunctionalTests/Dormant.FunctionalTests.csproj -c Release
```

## Run a single domain group (by filter)

```bash
# Todo domain only
dotnet test tests/Dormant.FunctionalTests/Dormant.FunctionalTests.csproj \
  --treenode-filter "/*/*/*Todo*/*"

# Scheduling domain only
dotnet test tests/Dormant.FunctionalTests/Dormant.FunctionalTests.csproj \
  --treenode-filter "/*/*/*Scheduling*/*"
```

Each `[Test]` is a use case: it uses the shared PostgreSQL database, performs the operation against
real data, and asserts the outcome. Test names state the capability (e.g.
`Duplicate_list_name_is_rejected`, `Resource_schedule_includes_bookings_and_participants`).

## Run the first-contact console (no Docker)

```bash
dotnet run --project samples/Dormant.Sample.Quickstart
# Optional: point at PostgreSQL instead of in-memory SQLite
DORMANT_SAMPLE_DB="Host=localhost;Username=postgres;Password=postgres;Database=dormant" \
  dotnet run --project samples/Dormant.Sample.Quickstart
```

## Where to look

| You want to see… | Open… |
|---|---|
| The schemas + constraints + scalars + inheritance | `tests/Dormant.FunctionalTests/Domain/*.dqls` |
| The queries/mutations (incl. shapes, `into`, `with`) | `tests/Dormant.FunctionalTests/Domain/*.dql` |
| How the session/provider is wired | `tests/Dormant.FunctionalTests/Infra/PostgresFixture.cs` |
| The runnable use cases | `tests/Dormant.FunctionalTests/UseCases/<Domain>/*.cs` |
| Which test proves which capability | `specs/013-showcase-samples/contracts/coverage-matrix.md` |

## Layout

```text
tests/Dormant.FunctionalTests/
├── Domain/          # DormantQL (.dqls/.dql) for both modules + user records → namespace ...Domain.<Module>
├── Infra/           # one shared PostgreSQL Testcontainers fixture            → namespace ...Infra
└── UseCases/
    ├── Todo/        # the [Test] demonstrations for the Todo domain           → namespace ...UseCases.Todo
    └── Scheduling/  # the [Test] demonstrations for the Scheduling domain     → namespace ...UseCases.Scheduling
```

## Troubleshooting

- **`Docker` / container errors**: ensure the Docker daemon is running; the suite requires it. The
  error is surfaced clearly rather than hanging.
- **First run is slow**: Testcontainers pulls `postgres:16-alpine` once; subsequent runs reuse it.
- **A constraint test "fails to insert"**: that is the demonstration — the test asserts the database
  *rejected* the violating write.
