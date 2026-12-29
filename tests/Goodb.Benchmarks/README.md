# Goodb.Benchmarks

Comparative benchmarks of **Goodb** against **Dapper.AOT**, **EF Core** (standard and compiled queries), and
**NHibernate** (standard and stateless sessions) over a shared in-memory SQLite database.

Before measuring, every library is verified to return the same data (for reads) or leave the same rows behind (for
writes).

## Running

```sh
# Equality check only
dotnet run -c Release --project tests/Goodb.Benchmarks -- check

# Dry smoke
dotnet run -c Release --project tests/Goodb.Benchmarks -- --filter '*' --job dry

# Full measurement
dotnet run -c Release --project tests/Goodb.Benchmarks -- --filter '*'
```
