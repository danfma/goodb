using System;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Goodb.Aot.SmokeTests;

/// <summary>
/// A logger factory that writes out every entry it is given, to nowhere, and counts them: the log of the SQL runs as in
/// an application, every level on, under Native AOT.
/// </summary>
internal sealed class CountingLog : ILoggerFactory, ILogger
{
    private int _written;

    public int Written => Volatile.Read(ref _written);

    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        if (formatter(state, exception).Length > 0)
        {
            Interlocked.Increment(ref _written);
        }
    }

    public void Dispose() { }
}
