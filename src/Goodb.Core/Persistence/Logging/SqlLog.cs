using System.Diagnostics;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence.Logging;

/// <summary>The log of one data source: where it writes, and whether with the values of parameters.</summary>
internal sealed class SqlLog(ILogger logger, ISqlDialect dialect, bool withValues)
{
    public ILogger Logger => logger;

    /// <summary>Whether any entry would be written. When none would, nothing is done for the log.</summary>
    public bool IsListening => logger.IsEnabled(LogLevel.Debug) || logger.IsEnabled(LogLevel.Error);

    /// <summary>The entry that the statement will have, started at <paramref name="started"/>.</summary>
    public StatementEntry Entry(AdmittedStatement statement, long started) =>
        new(this, statement, new BoundParameters(dialect, withValues), started);

    /// <summary>The milliseconds since <paramref name="started"/>.</summary>
    public static double Elapsed(long started) =>
        Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>The log that the options ask for, or none.</summary>
    public static SqlLog? From(ISqlDialect dialect, GoodbOptions options) =>
        options.LoggerFactory is { } factory
            ? new SqlLog(
                factory.CreateLogger(SqlLogEvents.Category),
                dialect,
                options.LogParameterValues
            )
            : null;
}
