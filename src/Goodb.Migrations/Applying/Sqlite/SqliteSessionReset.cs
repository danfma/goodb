namespace Goodb.Migrations.Applying.Sqlite;

/// <summary>What gives a session of SQLite what one has that has run nothing, but for what a connection cannot undo.</summary>
internal static class SqliteSessionReset
{
    /// <summary>The settings that decide what a statement does.</summary>
    public static IReadOnlyList<string> Statements { get; } =
    [
        "PRAGMA foreign_keys = ON",
        "PRAGMA legacy_alter_table = 0",
        "PRAGMA ignore_check_constraints = 0",
        "PRAGMA defer_foreign_keys = 0",
        "PRAGMA recursive_triggers = 0",
    ];

    /// <summary>The statements that drop the temporary objects, triggers and views first.</summary>
    public const string TemporaryObjects =
        "SELECT 'DROP ' || type || ' IF EXISTS temp.\"' || replace(name, '\"', '\"\"') || '\"' FROM sqlite_temp_schema "
        + "WHERE type IN ('table', 'view', 'trigger') AND name NOT LIKE 'sqlite~_%' ESCAPE '~' "
        + "ORDER BY type = 'table'";
}
