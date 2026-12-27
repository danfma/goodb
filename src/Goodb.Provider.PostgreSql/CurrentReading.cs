using Npgsql;

namespace Goodb.Provider.PostgreSql;

/// <summary>
/// The reader that an enumeration of the session is at. The driver has one reader object for all the statements of a
/// connection, so each reading has a number: one that outlives its transaction must not take the rows of another, nor
/// end it.
/// </summary>
/// <remarks>A struct that changes: keep it in a field that is not <c>readonly</c>.</remarks>
internal struct CurrentReading
{
    private NpgsqlDataReader? _reader;
    private int _number;

    public readonly bool IsRunning => _reader is not null;

    /// <summary>Whether a reading is the one that runs.</summary>
    public readonly bool Is(int number) => IsRunning && number == _number;

    /// <returns>The number of the reading.</returns>
    public int Start(NpgsqlDataReader reader)
    {
        _reader = reader;

        return ++_number;
    }

    /// <summary>Forgets the reading that runs, if one does.</summary>
    /// <returns>Its reader, which is then the caller's to dispose.</returns>
    public NpgsqlDataReader? Take()
    {
        var reader = _reader;
        _reader = null;

        return reader;
    }
}
