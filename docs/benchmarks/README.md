# Benchmark Results

## PostgreSQL (`postgresql/`, December 2026)

Median time per operation, from `tests/Goodb.Benchmarks.PostgreSql/run-in-docker.sh`: PostgreSQL 17 and .NET 10 in containers on
one Docker network, on an Apple Silicon laptop that was not idle. The round trip is far shorter than on a real network.

| Operation | Goodb | Dapper | EF Core 9 | Npgsql |
| --- | ---: | ---: | ---: | ---: |
| One row by key | 116 µs | 116 µs | 214 µs | 85 µs |
| One hundred rows | 164 µs | 168 µs | 255 µs | 163 µs |
| Twenty posts with ten comments each | 393 µs | 503 µs | 896 µs | |
| Update one row by key | 237 µs | 241 µs | 327 µs | |
| Two dependent inserts, both or neither | 314 µs | 376 µs | 431 µs | |

- Goodb and Dapper are level on flat reads and on the update. The spread of the key read and of the two inserts is too wide to
  call a winner there.
- An explicit transaction added about 30 µs to a read here. That is one round trip, so it grows with the network's latency.
- Goodb wins the nested read against a hand-written join, with half of Dapper's allocations. It sends each member of the collection
  as one typed array (feature 018). Before that it sent `jsonb` and lost, 581 µs to 469 µs. The machine was busier in the later run,
  so compare the ratios and not the times of the two runs.

The key read, the hundred rows and the two inserts were first distorted by other load on the machine, and were measured again on their own.

## SQLite (`Goodb.Benchmarks.*`, May 2026)

Taken before transactions became explicit: Goodb and Dapper opened one for every operation. The suite no longer does that, so a new
run is not comparable with these reports.
