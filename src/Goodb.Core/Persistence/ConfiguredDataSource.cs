using Goodb.Abstractions.Providers;
using Goodb.Core.Persistence.Logging;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence;

/// <summary>What a provider does to its data source so that the options of the application apply to it.</summary>
public static class ConfiguredDataSource
{
    /// <summary>The data source with what the options ask for around it.</summary>
    /// <param name="dataSource">The data source of the provider.</param>
    /// <param name="options">The options of the application.</param>
    /// <returns>The data source itself when the options ask for nothing.</returns>
    public static IDataSource Over(IDataSource dataSource, SessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(options);

        if (options.LoggerFactory is not { } factory)
        {
            return dataSource;
        }

        var log = new SqlLog(
            factory.CreateLogger(SqlLogEvents.Category),
            options.LogParameterValues
        );

        return new LoggedDataSource(dataSource, log);
    }
}
