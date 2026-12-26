# Goodb Comparative ORM Benchmarks

BenchmarkDotNet suite comparing **Goodb** against **Dapper** and **EF Core** across five
representative operations over one shared **in-memory SQLite** database. Feature spec:
`specs/008-orm-benchmarks/`.

> Insight.Database was evaluated and dropped: its auto-implemented repository and anonymous-type
> parameter paths bind the first call's parameter values and reuse them on every later call against
> Microsoft.Data.Sqlite (even with a registered custom `InsightDbProvider`), which crashes inserts
> (duplicate key) and silently corrupts deletes. Only dictionary parameters bound correctly, which
> is not how the library is meant to be used — so it was removed rather than benchmarked unfairly.

## Run

```bash
# Full comparison (all operations, all libraries)
dotnet run -c Release --project tests/Goodb.Benchmarks

# One operation
dotnet run -c Release --project tests/Goodb.Benchmarks -- --filter '*ReadByKey*'

# One library across all operations
dotnet run -c Release --project tests/Goodb.Benchmarks -- --filter '*EfCore*'

# Fast smoke (each benchmark once — what CI runs; not a perf gate)
dotnet run -c Release --project tests/Goodb.Benchmarks -- --job dry --filter '*'
```

Each operation is one BenchmarkDotNet group with three methods — `Goodb` (baseline), `Dapper`,
`EfCore`. `MemoryDiagnoser` reports allocated bytes/op; the ratio and rank columns show relative
standing against the Goodb baseline.

If it stops with "Found more than one matching project file", this checkout contains other copies of the repository (Zed's grammar
clone under `tooling/zed-goodbql/grammars/`, or agent worktrees under `.claude/worktrees/`). BenchmarkDotNet searches all of them:
run it from a checkout without copies.

## Operations

| Class | Operation |
|-------|-----------|
| `ReadByKeyBenchmarks` | fetch one product by primary key |
| `FilteredReadBenchmarks` | fetch all products in a category (fully materialized) |
| `InsertBenchmarks` | insert one row |
| `UpdateBenchmarks` | set one row's quantity by key |
| `DeleteBenchmarks` | delete one row by key |

`LoggedReadByKeyBenchmarks` compares Goodb with itself: the same read with a logger of the SQL (050) that has `Debug` off,
and with the category off.

## Measurement policy (read results in this light)

- **Relative, not absolute.** Results are relative library overhead on one machine, not
  production throughput. There is no network here, so extra round trips are invisible: use
  `tests/Goodb.Benchmarks.PostgreSql` to compare what a networked database costs.
- **One shared schema + seed.** Goodb's generator owns the DDL (`"bench.product"`);
  `GoodbSqlite.EnsureCreatedAsync` creates it and the kept-alive session factory holds the
  shared-cache in-memory database alive. Dapper and EF Core bind to that same table — there is no
  second hand-written schema. Seed is ~1,000 rows over ~10 categories with a fixed RNG (deterministic).
- **Async everywhere.** Every operation uses each library's async API and async connections.
- **One commit per operation.** Every operation is a single statement, so no library opens an explicit
  transaction: each statement commits on its own (feature 017).
- **Per-operation handle.** Each measured call acquires its library's per-operation handle (Goodb
  session / fresh `DbContext` / opened `SqliteConnection`), reflecting realistic per-request cost.
- **EF tracking.** EF reads use `AsNoTracking()` (Dapper never tracks); EF update and delete use the
  set-based `ExecuteUpdate`/`ExecuteDelete` (each followed by `SaveChangesAsync`) so every library
  issues a single statement; EF insert uses the tracked `Add` + `SaveChanges` path.
- **Goodb insert returns the entity** via `RETURNING` (its idiom); Dapper issues a bare `INSERT`.
- **Write isolation.** Setup/seed/warmup are outside the measured region. Inserts use fresh keys;
  updates use per-library scratch rows; deletes consume a per-method key pool refilled in
  `[IterationCleanup]`, so no library's writes perturb another's.
- **Provider notes.** Dapper needs Guid/decimal type handlers (SQLite stores both as TEXT — see
  `DapperSqliteSetup`). EF Core and Goodb handle these conversions internally.
- **Not AOT.** The harness is not AOT/trimmed — EF Core and Dapper use runtime reflection. This
  isolates that from Goodb's AOT-clean shipped library.

## Adding a new operation

The per-library group is one class deriving from `BenchmarkBase` (which owns the shared `Harness`
lifecycle). To add an operation:

1. Create `Benchmarks/<Name>Benchmarks.cs` deriving from `BenchmarkBase`.
2. Add a `[Benchmark]` method per library — mark the Goodb one `[Benchmark(Baseline = true)]`.
3. Use `Harness` for the shared database (`OpenGoodbSessionAsync`, `OpenConnectionAsync`,
   `NewEfContext`, seeded keys/category). For Goodb queries/mutations, add the unit to
   `schema/bench.goql`.
4. If the operation needs extra preparation, override `GlobalSetup` and call `base.GlobalSetup()`
   first (see `DeleteBenchmarks`).

BenchmarkSwitcher discovers the class automatically — it appears for all libraries in the next run
with no other changes.
