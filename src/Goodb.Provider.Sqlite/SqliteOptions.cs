using Goodb.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite;

/// <summary>What an application turns on in the configuration of SQLite.</summary>
public sealed record SqliteOptions : GoodbOptions
{
    /// <summary>
    /// Run on each connection that is opened for a session, to register on it the functions that the schema declares.
    /// </summary>
    public Action<SqliteConnection>? ConfigureConnection { get; init; }
}
