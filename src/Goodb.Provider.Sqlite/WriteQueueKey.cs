using System;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Goodb.Provider.Sqlite;

/// <summary>
/// Identifies a SQLite database shared across connections inside this process so writers targeting it share one FIFO
/// <see cref="WriteQueue"/>. Private in-memory and temporary databases have no key.
/// </summary>
internal readonly struct WriteQueueKey : IEquatable<WriteQueueKey>
{
    private static readonly StringComparer Comparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly string _value;

    private WriteQueueKey(string value) => _value = value;

    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public bool Equals(WriteQueueKey other) => Comparer.Equals(_value, other._value);

    public override bool Equals(object? obj) => obj is WriteQueueKey other && Equals(other);

    public override int GetHashCode() => _value is null ? 0 : Comparer.GetHashCode(_value);

    public override string ToString() => _value ?? string.Empty;

    public static bool operator ==(WriteQueueKey left, WriteQueueKey right) => left.Equals(right);

    public static bool operator !=(WriteQueueKey left, WriteQueueKey right) => !left.Equals(right);

    public static WriteQueueKey ForFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return new WriteQueueKey("file:" + path);
    }

    public static WriteQueueKey ForSharedMemory(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return new WriteQueueKey("memory:" + name);
    }

    public static WriteQueueKey? From(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var file = raw.sqlite3_db_filename(connection.Handle, "main").utf8_to_string();

        if (!string.IsNullOrEmpty(file))
        {
            return ForFile(file);
        }

        var builder = new SqliteConnectionStringBuilder(connection.ConnectionString);
        var dataSource = builder.DataSource;

        if (string.IsNullOrEmpty(dataSource) || !HasSharedCache(builder, dataSource))
        {
            return null;
        }

        var name = SharedMemoryName(dataSource);

        return name is null ? null : ForSharedMemory(name);
    }

    private static bool HasSharedCache(SqliteConnectionStringBuilder builder, string dataSource)
    {
        if (builder.Cache == SqliteCacheMode.Shared)
        {
            return true;
        }

        if (!dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var queryStart = dataSource.IndexOf('?');

        return queryStart >= 0 && HasQueryParameter(dataSource[(queryStart + 1)..], "cache=shared");
    }

    private static string? SharedMemoryName(string dataSource)
    {
        if (!dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return dataSource.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
                ? null
                : dataSource;
        }

        var withoutScheme = dataSource["file:".Length..];
        var queryStart = withoutScheme.IndexOf('?');
        var name = queryStart < 0 ? withoutScheme : withoutScheme[..queryStart];

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static bool HasQueryParameter(string query, string expected)
    {
        var remaining = query.AsSpan();

        while (!remaining.IsEmpty)
        {
            var separator = remaining.IndexOf('&');
            var segment = separator < 0 ? remaining : remaining[..separator];

            if (segment.Equals(expected.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (separator < 0)
            {
                break;
            }

            remaining = remaining[(separator + 1)..];
        }

        return false;
    }
}
