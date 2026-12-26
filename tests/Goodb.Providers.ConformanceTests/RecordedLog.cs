using System.Collections.Concurrent;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Microsoft.Extensions.Logging;

namespace Goodb.Providers.ConformanceTests;

/// <summary>One entry as a provider of logging would receive it.</summary>
internal sealed record LoggedEntry(
    string Category,
    LogLevel Level,
    EventId Event,
    string Message,
    IReadOnlyDictionary<string, object?> Properties,
    Exception? Exception
)
{
    public string Sql => (string)Properties["Sql"]!;

    public string Parameters => (string)Properties["Parameters"]!;

    public int Rows => (int)Properties["Rows"]!;
}

/// <summary>A logger factory that keeps what is logged at <see cref="MinimumLevel"/> and above.</summary>
internal sealed class RecordedLog(LogLevel minimumLevel = LogLevel.Debug) : ILoggerFactory
{
    private readonly ConcurrentQueue<LoggedEntry> _entries = new();

    public LogLevel MinimumLevel { get; } = minimumLevel;

    public IReadOnlyList<LoggedEntry> Entries => [.. _entries];

    public PostgreSqlOptions ForPostgreSql(bool values = false) =>
        new() { LoggerFactory = this, LogParameterValues = values };

    public SqliteOptions ForSqlite(bool values = false) =>
        new() { LoggerFactory = this, LogParameterValues = values };

    public void Clear() => _entries.Clear();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

    public void Dispose() { }

    /// <summary>
    /// For the tests that run with and without the log: what a session does must not change for it (050). Logged, every
    /// level is on and the values are written, which puts the whole of the log in the way.
    /// </summary>
    public static PostgreSqlOptions PostgreSqlWhen(bool logged) =>
        logged ? new RecordedLog().ForPostgreSql(values: true) : new PostgreSqlOptions();

    /// <summary>As <see cref="PostgreSqlWhen"/>, for SQLite.</summary>
    public static SqliteOptions SqliteWhen(bool logged) =>
        logged ? new RecordedLog().ForSqlite(values: true) : new SqliteOptions();

    private sealed class Logger(RecordedLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && logLevel >= log.MinimumLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            var properties = ((IReadOnlyList<KeyValuePair<string, object?>>)state!).ToDictionary(
                x => x.Key,
                x => x.Value
            );

            var message = formatter(state, exception);

            log._entries.Enqueue(
                new LoggedEntry(category, logLevel, eventId, message, properties, exception)
            );
        }
    }
}
