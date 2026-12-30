using System;
using Goodb.Abstractions.Providers;
using Goodb.Provider.Sqlite;
using SQLitePCL;

namespace Goodb.Tool.Databases;

/// <summary>Databases that have nothing, and go with their data source.</summary>
internal static class EmptyDatabases
{
    /// <summary>
    /// A SQLite database in memory, which no statement can leave: with no database to attach, neither <c>ATTACH</c> nor
    /// <c>VACUUM INTO</c> of a <c>sql</c> block writes a file.
    /// </summary>
    public static IDataSource Sqlite() =>
        GoodbSqlite.CreateDataSource(
            $"Data Source=goodb_empty_{Guid.NewGuid():N};Mode=Memory;Cache=Shared",
            new SqliteOptions
            {
                ConfigureConnection = x =>
                    raw.sqlite3_limit(x.Handle, raw.SQLITE_LIMIT_ATTACHED, 0),
            }
        );
}
