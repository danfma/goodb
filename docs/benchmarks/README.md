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

- Goodb and Dapper are level on flat reads and on the update. The spread of the key read is too wide to call a winner there.
- An explicit transaction added about 30 µs to a read here. That is one round trip, so it grows with the network's latency.
- Goodb wins the nested read against a hand-written join, with half of Dapper's allocations. It sends each member of the collection
  as one typed array (feature 018). Before that it sent `jsonb` and lost, 581 µs to 469 µs. The machine was busier in the later run,
  so compare the ratios and not the times of the two runs.

The key read and the hundred rows were first distorted by other load on the machine, and were measured again on their own.

### Inserts of a parent and its children (feature 053)

Since the statements of a `with` block travel together, these were measured again, without and with the feature, on another
machine than the table above: an arm64 Linux VM, client on the host and PostgreSQL 17 in a container. Each was run twice; the
two medians show how far the times drift between runs, so compare the columns of one run.

| Operation | Run | Goodb before | Goodb | Dapper | EF Core 9 |
| --- | --- | ---: | ---: | ---: | ---: |
| Two dependent inserts, both or neither | 1 | 456 µs | 337 µs | 621 µs | 762 µs |
| Two dependent inserts, both or neither | 2 | 682 µs | 340 µs | 605 µs | 916 µs |
| A parent and two children, all or none | 1 | 599 µs | 326 µs | 556 µs | 662 µs |
| A parent and two children, all or none | 2 | 865 µs | 406 µs | 858 µs | 1,403 µs |

- "Goodb before" is from the run without the feature; Dapper took 412 µs and 625 µs beside it for the two inserts, and 552 µs
  and 880 µs for the two children. Against Dapper in its own run, Goodb went from 1.0–1.1 times its time to 0.5–0.6.
- Goodb allocates 5.8 KB for the two inserts (7.6 KB before) and 7.1 KB for the two children (10.3 KB before).

## SQLite (`Goodb.Benchmarks.*`, May 2026)

Taken before transactions became explicit: Goodb and Dapper opened one for every operation. The suite no longer does that, so a new
run is not comparable with these reports.
