using BenchmarkDotNet.Attributes;
using Goodb.Abstractions.Sessions;
using Goodb.Benchmarks.Infrastructure;
using Goodb.Core.Persistence;
using Goodb.Provider.Sqlite;
using Microsoft.Extensions.Logging;
using GoodbProduct = Goodb.Benchmarks.Schema.Bench.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>What a read by key pays for the log of the SQL (050), against the same read without it.</summary>
public class LoggedReadByKeyBenchmarks : BenchmarkBase
{
    private ISessionFactory _withoutDebug = null!;
    private ISessionFactory _off = null!;

    public override async Task GlobalSetup()
    {
        await base.GlobalSetup();

        _withoutDebug = Logged(LogLevel.Information);
        _off = Logged(LogLevel.None);
    }

    [Benchmark(Baseline = true)]
    public async Task<GoodbProduct?> WithoutOptions()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();

        return await session.GetAsync<GoodbProduct>(Harness.ReadKey);
    }

    /// <summary>The usual configuration: debug off, failures would be logged.</summary>
    [Benchmark]
    public async Task<GoodbProduct?> DebugOff()
    {
        await using var session = await _withoutDebug.OpenSessionAsync();

        return await session.GetAsync<GoodbProduct>(Harness.ReadKey);
    }

    /// <summary>The category turned off altogether.</summary>
    [Benchmark]
    public async Task<GoodbProduct?> CategoryOff()
    {
        await using var session = await _off.OpenSessionAsync();

        return await session.GetAsync<GoodbProduct>(Harness.ReadKey);
    }

    // The database is in memory and shared, so these factories read what the harness seeded.
    private ISessionFactory Logged(LogLevel level) =>
        GoodbSqlite.CreateSessionFactory(
            Harness.ConnectionString,
            new SessionOptions { LoggerFactory = new SilentLog(level) }
        );
}
