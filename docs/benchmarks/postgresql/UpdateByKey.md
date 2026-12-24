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
| Goodb  | 238.3 μs | 14.13 μs | 15.71 μs | 236.9 μs |  1.00 |    0.09 |  1.0417 |   3.04 KB |        1.00 |
| Dapper | 248.9 μs | 25.82 μs | 29.73 μs | 241.1 μs |  1.05 |    0.14 |  1.0299 |   3.03 KB |        1.00 |
| EfCore | 340.4 μs | 30.54 μs | 31.36 μs | 327.2 μs |  1.43 |    0.16 | 18.8172 |  43.81 KB |       14.44 |
