using Goodb.Abstractions.Querying;
using Npgsql;

namespace Goodb.Provider.PostgreSql.Io;

/// <summary>Reads a collection that travels as one typed array per column, NULL when there are no elements.</summary>
internal sealed class PostgreSqlCollectionReader(NpgsqlDataReader reader, int firstOrdinal)
    : ICollectionReader
{
    private int _ordinal = firstOrdinal;

    public T[] ReadColumn<T>()
    {
        var ordinal = _ordinal++;
        return reader.IsDBNull(ordinal) ? [] : reader.GetFieldValue<T[]>(ordinal);
    }
}
