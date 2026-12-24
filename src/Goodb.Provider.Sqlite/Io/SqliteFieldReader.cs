using Goodb.Abstractions.Querying;
using Microsoft.Data.Sqlite;

namespace Goodb.Provider.Sqlite.Io;

/// <summary>An <see cref="IFieldReader"/> over a <see cref="SqliteDataReader"/>. Typed reads dispatch to the
/// driver's <see cref="SqliteDataReader.GetFieldValue{T}(int)"/> (TEXT→Guid/DateTime affinity reads included).</summary>
internal sealed class SqliteFieldReader(SqliteDataReader reader) : IFieldReader
{
    public bool IsNull(int ordinal) => reader.IsDBNull(ordinal);

    public T GetValue<T>(int ordinal) => reader.GetFieldValue<T>(ordinal);

    // SQLite hands over TEXT as its UTF-8 bytes, which is what the JSON reader works on.
    public ICollectionReader GetCollection(int ordinal) =>
        new SqliteCollectionReader(reader.GetFieldValue<byte[]>(ordinal));
}
