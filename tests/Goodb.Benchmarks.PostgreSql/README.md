# Goodb.Benchmarks.PostgreSql

Comparative benchmarks of **Goodb** against **Dapper.AOT**, **EF Core** (standard, split, and compiled queries), and
**NHibernate** (standard and stateless sessions) over a real PostgreSQL instance.

Before measuring, every library is verified to return the same data (for reads) or leave the same rows behind (for
writes).

## Running

```sh
# Full orchestrated run (SQLite, PostgreSQL direct, PostgreSQL with 1 ms delay, first call, wire counts)
tooling/benchmarks/run-all.sh <version>

# Short trial run (1 round, --job short, marked as trial)
tooling/benchmarks/run-all.sh --trial <version>-trial

# Equality check alone (starts a PostgreSQL container if GOODB_BENCH_POSTGRES is unset)
dotnet run -c Release --project tests/Goodb.Benchmarks.PostgreSql -- check

# Dry smoke
dotnet run -c Release --project tests/Goodb.Benchmarks.PostgreSql -- --filter '*' --job dry
```
