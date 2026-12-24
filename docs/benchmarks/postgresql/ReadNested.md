```

BenchmarkDotNet v0.14.0, Ubuntu 24.04.5 LTS (Noble Numbat) (container)
Unknown processor
.NET SDK 10.0.402
  [Host]     : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD
  Job-YJVXPJ : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4  

```
| Method | Mean     | Error    | StdDev   | Median   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------- |---------:|---------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| Goodb  | 584.2 μs | 12.19 μs | 13.54 μs | 580.6 μs |  1.00 |    0.03 | 17.0455 |  39.08 KB |        1.00 |
| Dapper | 465.8 μs | 22.11 μs | 22.70 μs | 468.9 μs |  0.80 |    0.04 | 24.8963 |  51.57 KB |        1.32 |
| EfCore | 774.5 μs | 53.75 μs | 55.20 μs | 766.5 μs |  1.33 |    0.10 | 57.6923 | 120.11 KB |        3.07 |
