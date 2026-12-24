```

BenchmarkDotNet v0.14.0, Ubuntu 24.04.5 LTS (Noble Numbat) (container)
Unknown processor
.NET SDK 10.0.402
  [Host]     : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD
  Job-ABIOYM : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4  

```
| Method             | Mean      | Error     | StdDev    | Median    | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------------------- |----------:|----------:|----------:|----------:|------:|--------:|--------:|----------:|------------:|
| Goodb              | 115.34 μs | 23.659 μs | 26.297 μs | 116.39 μs |  1.05 |    0.33 |  1.3021 |   3.43 KB |        1.00 |
| GoodbInTransaction | 146.63 μs | 18.240 μs | 19.517 μs | 146.51 μs |  1.33 |    0.34 |  2.0161 |    4.5 KB |        1.31 |
| Dapper             | 113.10 μs | 18.167 μs | 20.193 μs | 116.46 μs |  1.03 |    0.29 |  1.4368 |   3.25 KB |        0.95 |
| EfCore             | 220.08 μs | 21.292 μs | 24.520 μs | 213.56 μs |  2.00 |    0.48 | 20.1794 |  42.28 KB |       12.32 |
| Npgsql             |  85.95 μs |  4.377 μs |  4.865 μs |  85.22 μs |  0.78 |    0.17 |  1.2097 |   2.56 KB |        0.75 |
