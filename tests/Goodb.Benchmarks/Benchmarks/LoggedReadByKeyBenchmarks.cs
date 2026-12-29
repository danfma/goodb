using BenchmarkDotNet.Attributes;
using Goodb.Abstractions.Sessions;
using Goodb.Benchmarks.Logging;
using Goodb.Benchmarks.Schema.Bench;
using Goodb.Provider.Sqlite;
using Microsoft.Extensions.Logging;
using GoodbProduct = Goodb.Benchmarks.Schema.Bench.Product;

namespace Goodb.Benchmarks.Benchmarks;

/// <summary>What a read by key pays for SQL logging, against the same read without it.</summary>
public class LoggedReadByKeyBenchmarks : ReadBenchmarkBase
{
    private ISessionFactory _withoutDebug = null!;
    private ISessionFactory _off = null!;

    public override string Shape => "id name category price quantity";

    public override async Task SetUpAsync()
    {
        await base.SetUpAsync();
        _withoutDebug = Logged(LogLevel.Information);
        _off = Logged(LogLevel.None);
    }

    public override async Task CleanUpAsync()
    {
        await _withoutDebug.DisposeAsync();
        await _off.DisposeAsync();
        await base.CleanUpAsync();
    }

    [Benchmark(Baseline = true)]
    public async Task<GoodbProduct?> WithoutOptions()
    {
        await using var session = await Harness.OpenGoodbSessionAsync();

        return await session.GetAsync(new ProductKey(Harness.ReadKey));
    }

    /// <summary>The usual configuration: debug off, failures would be logged.</summary>
    [Benchmark]
    public async Task<GoodbProduct?> DebugOff()
    {
        await using var session = await _withoutDebug.OpenSessionAsync();

        return await session.GetAsync(new ProductKey(Harness.ReadKey));
    }

    /// <summary>The category turned off altogether.</summary>
    [Benchmark]
    public async Task<GoodbProduct?> CategoryOff()
    {
        await using var session = await _off.OpenSessionAsync();

        return await session.GetAsync(new ProductKey(Harness.ReadKey));
    }

    // The database is in memory and shared, so these factories read what the harness seeded.
    private ISessionFactory Logged(LogLevel level) =>
        GoodbSqlite.CreateSessionFactory(
            Harness.ConnectionString,
            new SqliteOptions { LoggerFactory = new SilentLog(level) }
        );
}
