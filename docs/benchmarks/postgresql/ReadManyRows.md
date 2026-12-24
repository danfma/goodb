```

BenchmarkDotNet v0.14.0, Ubuntu 24.04.5 LTS (Noble Numbat) (container)
Unknown processor
.NET SDK 10.0.402
  [Host]     : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD
  Job-ABIOYM : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4  

```
| Method             | Mean     | Error    | StdDev   | Median   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------------- |---------:|---------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| Goodb              | 163.8 μs |  2.26 μs |  2.32 μs | 164.0 μs |  1.00 |    0.02 |  9.6154 |  19.87 KB |        1.00 |
| GoodbInTransaction | 200.8 μs | 11.96 μs | 12.80 μs | 195.3 μs |  1.23 |    0.08 |  8.6806 |  20.92 KB |        1.05 |
| Dapper             | 167.8 μs |  2.03 μs |  2.26 μs | 167.9 μs |  1.02 |    0.02 | 13.9116 |   28.5 KB |        1.43 |
| EfCore             | 260.8 μs | 19.22 μs | 18.88 μs | 255.4 μs |  1.59 |    0.11 | 36.9231 |   76.5 KB |        3.85 |
| Npgsql             | 163.4 μs |  6.32 μs |  6.76 μs | 162.9 μs |  1.00 |    0.04 |  9.1912 |  19.32 KB |        0.97 |
