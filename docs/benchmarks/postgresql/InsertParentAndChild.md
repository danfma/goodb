```

BenchmarkDotNet v0.14.0, Docker Hardened Images/Debian GNU/Linux 13 (trixie)
Unknown processor
.NET SDK 10.0.405
  [Host]     : .NET 10.0.16 (10.0.1626.57010), Arm64 RyuJIT AdvSIMD
  Job-RKFCRH : .NET 10.0.16 (10.0.1626.57010), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4

```
| Method | Mean     | Error     | StdDev    | Median   | Ratio | RatioSD | Allocated | Alloc Ratio |
|------- |---------:|----------:|----------:|---------:|------:|--------:|----------:|------------:|
| Goodb  | 329.8 us |  24.79 us |  27.55 us | 337.1 us |  1.01 |    0.12 |   5.79 KB |        1.00 |
| Dapper | 622.7 us |  24.90 us |  28.68 us | 620.9 us |  1.90 |    0.19 |   5.15 KB |        0.89 |
| EfCore | 811.6 us | 196.76 us | 226.58 us | 761.8 us |  2.48 |    0.71 |  57.23 KB |        9.88 |
