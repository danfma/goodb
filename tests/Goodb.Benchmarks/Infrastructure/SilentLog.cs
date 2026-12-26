using Microsoft.Extensions.Logging;

namespace Goodb.Benchmarks.Infrastructure;

/// <summary>
/// A logger factory that takes entries of <paramref name="minimumLevel"/> and above and does nothing with them, so what
/// is measured is the cost of Goodb and not that of a sink.
/// </summary>
internal sealed class SilentLog(LogLevel minimumLevel) : ILoggerFactory, ILogger
{
    public ILogger CreateLogger(string categoryName) => this;

    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) =>
        logLevel != LogLevel.None && logLevel >= minimumLevel;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter
    )
    {
        // Taken and dropped.
    }

    public void Dispose() { }
}
