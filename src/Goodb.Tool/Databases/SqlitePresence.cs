namespace Goodb.Tool.Databases;

/// <summary>What a SQLite connection string was found to name.</summary>
internal enum SqlitePresence
{
    /// <summary>A database in a file.</summary>
    Kept,

    /// <summary>A database without a file, which goes with the process.</summary>
    Fleeting,

    /// <summary>A path without a file.</summary>
    Absent,
}
