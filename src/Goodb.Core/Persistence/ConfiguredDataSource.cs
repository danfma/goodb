using Goodb.Abstractions.Providers;
using Goodb.Core.Persistence.Logging;
using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence;

/// <summary>
/// What a provider does to its data source so that the options of the application apply to it. For who writes a
/// provider; an application gives its options to the factory of its provider. It is applied once: a data source
/// configured twice logs each statement twice.
/// </summary>
public static class ConfiguredDataSource
{
    /// <summary>The data source with what the options ask for around it.</summary>
    /// <param name="create">
    /// Makes the data source of the provider, after the logger was made: when that throws, there is no data source to close.
    /// </param>
    /// <param name="dialect">The dialect of the provider, whose placeholders the log names.</param>
    /// <param name="options">The options of the application.</param>
    /// <returns>The data source itself when the options ask for nothing.</returns>
    public static IDataSource Over(
        Func<IDataSource> create,
        ISqlDialect dialect,
        GoodbOptions options
    )
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);

        if (options.LoggerFactory is not { } factory)
        {
            return create();
        }

        var log = new SqlLog(
            factory.CreateLogger(SqlLogEvents.Category),
            dialect,
            options.LogParameterValues
        );

        return new LoggedDataSource(create(), log);
    }
}
