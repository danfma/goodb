```

BenchmarkDotNet v0.14.0, Docker Hardened Images/Debian GNU/Linux 13 (trixie)
Unknown processor
.NET SDK 10.0.405
  [Host]     : .NET 10.0.16 (10.0.1626.57010), Arm64 RyuJIT AdvSIMD
  Job-RKFCRH : .NET 10.0.16 (10.0.1626.57010), Arm64 RyuJIT AdvSIMD

IterationCount=20  IterationTime=200ms  WarmupCount=4

```
| Method | Mean     | Error    | StdDev   | Median   | Ratio | RatioSD | Allocated | Alloc Ratio |
|------- |---------:|---------:|---------:|---------:|------:|--------:|----------:|------------:|
| Goodb  | 325.0 us |  5.47 us |  6.08 us | 326.0 us |  1.00 |    0.03 |   7.06 KB |        1.00 |
| Dapper | 554.6 us |  6.32 us |  6.76 us | 555.7 us |  1.71 |    0.04 |    7.5 KB |        1.06 |
| EfCore | 651.8 us | 79.77 us | 85.35 us | 662.2 us |  2.01 |    0.26 |   65.8 KB |        9.33 |
