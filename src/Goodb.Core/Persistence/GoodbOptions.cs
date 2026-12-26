using Microsoft.Extensions.Logging;

namespace Goodb.Core.Persistence;

/// <summary>
/// What an application turns on in the configuration of any database. Each provider derives its own options from it.
/// </summary>
public abstract record GoodbOptions
{
    /// <summary>
    /// Where the statements are logged, in the category <c>Goodb.Sql</c>. Without one, nothing is logged and nothing is
    /// paid.
    /// </summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    /// <summary>
    /// Whether the values of the parameters are written in the log. They are data of the application, often private, so
    /// by default an entry names only the positions.
    /// </summary>
    public bool LogParameterValues { get; init; }
}
