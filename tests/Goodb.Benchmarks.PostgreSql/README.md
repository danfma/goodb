# Goodb PostgreSQL Benchmarks

Compares **Goodb** with **Dapper**, **EF Core** and plain **Npgsql** on a real PostgreSQL, where round trips dominate. The
in-memory SQLite suite (`tests/Goodb.Benchmarks`) isolates library overhead and cannot show them.

## Run

```bash
# macOS and Windows (also works on Linux): client and server on one Docker network
tests/Goodb.Benchmarks.PostgreSql/run-in-docker.sh
tests/Goodb.Benchmarks.PostgreSql/run-in-docker.sh --filter '*ReadNested*'

# Linux: starts a container and connects to it directly
dotnet run -c Release --project tests/Goodb.Benchmarks.PostgreSql -- --filter '*'

# Your own server. The suite drops and recreates the schema "bench" there.
GOODB_BENCH_POSTGRES='Host=…' dotnet run -c Release --project tests/Goodb.Benchmarks.PostgreSql -- --filter '*'
```

**Do not trust `dotnet run` on macOS or Windows.** Docker Desktop's port forwarding adds several milliseconds to every response
larger than about 8 KB. It once made Goodb look 16 times faster than Dapper at the nested read, only because its response was just
under that size.

If it stops with "Found more than one matching project file", this checkout contains other copies of the repository (Zed's grammar
clone under `tooling/zed-goodbql/grammars/`, or agent worktrees under `.claude/worktrees/`). BenchmarkDotNet searches all of them:
run it from a checkout without copies, or use `run-in-docker.sh`, which sends only the sources.

## Operations

| Class | What it does |
| --- | --- |
| `ReadByKey` | one row by primary key; `GoodbInTransaction` adds an explicit transaction to show its cost |
| `ReadManyRows` | one hundred rows by an indexed column |
| `ReadNested` | twenty posts with ten comments each, in one round trip in every library |
| `UpdateByKey` | one column of one row, one statement in every library |
| `InsertParentAndChild` | two dependent inserts, both or neither |
| `InsertParentAndTwoChildren` | a parent and two children, all or none; one round trip in Goodb (053) |

## Policy

- No library opens a transaction for a single statement. `InsertParentAndChild` is atomic in all of them, each in its usual way.
- Every operation takes its handle (session, connection, context) from a warm pool and gives it back.
- EF Core reads without tracking and stays on version 9, because version 10 needs Npgsql 10 and every library must run on the
  driver Goodb ships.
- Compare ratios within one run. Absolute times depend on the machine.
