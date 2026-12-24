```

BenchmarkDotNet v0.14.0, Ubuntu 24.04.5 LTS (Noble Numbat) (container)
Unknown processor
.NET SDK 10.0.402
  [Host]     : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD
  Job-ABIOYM : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4  

```
| Method | Mean     | Error    | StdDev   | Median   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------- |---------:|---------:|---------:|---------:|------:|--------:|--------:|----------:|------------:|
| Goodb  | 318.9 μs | 53.97 μs | 62.15 μs | 313.7 μs |  1.04 |    0.28 |  2.4510 |   7.09 KB |        1.00 |
| Dapper | 347.9 μs | 81.91 μs | 91.04 μs | 375.8 μs |  1.13 |    0.36 |  1.9194 |   5.28 KB |        0.74 |
| EfCore | 427.5 μs | 34.93 μs | 35.87 μs | 430.9 μs |  1.39 |    0.29 | 26.5152 |  57.45 KB |        8.10 |
