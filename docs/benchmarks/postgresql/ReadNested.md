```

BenchmarkDotNet v0.14.0, Ubuntu 24.04.5 LTS (Noble Numbat) (container)
Unknown processor
.NET SDK 10.0.402
  [Host]     : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD
  Job-HQEPLK : .NET 10.0.13 (10.0.1326.50504), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4  

```
| Method | Mean     | Error     | StdDev    | Median   | Ratio | RatioSD | Gen0    | Allocated | Alloc Ratio |
|------- |---------:|----------:|----------:|---------:|------:|--------:|--------:|----------:|------------:|
| Goodb  | 402.7 μs |  27.61 μs |  31.80 μs | 393.0 μs |  1.01 |    0.11 | 12.5000 |  25.75 KB |        1.00 |
| Dapper | 519.1 μs |  32.71 μs |  37.66 μs | 502.9 μs |  1.30 |    0.13 | 24.9110 |  51.57 KB |        2.00 |
| EfCore | 990.5 μs | 176.45 μs | 203.20 μs | 895.5 μs |  2.47 |    0.53 | 52.6316 | 120.22 KB |        4.67 |
