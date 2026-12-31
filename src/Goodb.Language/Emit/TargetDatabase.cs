using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Emit;

/// <summary>Where the schema of a project has to run (077, 095).</summary>
internal enum TargetDatabase
{
    /// <summary>PostgreSQL and SQLite.</summary>
    Every,

    /// <summary>PostgreSQL alone, so that what is said only for SQLite is not said.</summary>
    PostgreSql,

    /// <summary>SQLite alone, so that what is said only for PostgreSQL is not said.</summary>
    Sqlite,
}

/// <summary>What is wrong with how a project says its databases (095).</summary>
internal enum DatabasesProblem
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>It says none.</summary>
    Missing,

    /// <summary>It says them by the name that the property had (077).</summary>
    Renamed,

    /// <summary>It names one that there is not.</summary>
    Unrecognized,
}

/// <summary>The databases of a project, as it says them.</summary>
/// <param name="Database">What the project is judged for, also when something is wrong.</param>
/// <param name="Problem">What is wrong with what it says.</param>
internal readonly record struct SaidDatabases(TargetDatabase Database, DatabasesProblem Problem);

/// <summary>The build property <c>GoodbDatabases</c>.</summary>
internal static class TargetDatabases
{
    public const string PropertyName = "GoodbDatabases";

    /// <summary>The name of the property before it was a list (077).</summary>
    public const string FormerPropertyName = "GoodbDatabase";

    /// <summary>
    /// The list as the build gives it to the generator, which gets its settings in a file where <c>;</c> starts a comment.
    /// </summary>
    public const string HandedOverPropertyName = "_GoodbDatabases";

    // The second one stands for the first where the build hands the list over.
    private static readonly char[] Separators = [';', '|'];

    /// <summary>Parses the list, ignoring the case and the order of its names, and spaces around them.</summary>
    /// <param name="value">The value of the property.</param>
    /// <param name="former">The value of the property that it replaces.</param>
    public static SaidDatabases Parse(string? value, string? former)
    {
        var said = Parse(value);

        if (string.IsNullOrWhiteSpace(former))
        {
            return said;
        }

        // One error is enough: the project is judged for what it meant.
        var meant = said.Problem == DatabasesProblem.None ? said : Parse(former);

        return meant with
        {
            Problem = DatabasesProblem.Renamed,
        };
    }

    /// <summary>The value of the property that says <paramref name="database"/>.</summary>
    public static string Written(TargetDatabase database) =>
        database switch
        {
            TargetDatabase.PostgreSql => "PostgreSql",
            TargetDatabase.Sqlite => "Sqlite",
            _ => "PostgreSql;Sqlite",
        };

    /// <summary>What a message calls the one database of a project.</summary>
    public static string NameOf(ISqlDialectRenderer renderer) =>
        renderer.Database == DatabaseName.PostgreSql ? "PostgreSQL" : "SQLite";

    public static bool IsPostgreSqlAlone(this TargetDatabase database) =>
        database == TargetDatabase.PostgreSql;

    public static bool IsSqliteAlone(this TargetDatabase database) =>
        database == TargetDatabase.Sqlite;

    private static SaidDatabases Parse(string? value)
    {
        var onPostgreSql = false;
        var onSqlite = false;

        foreach (var part in (value ?? string.Empty).Split(Separators))
        {
            switch (part.Trim().ToLowerInvariant())
            {
                case "":
                    break;
                case "postgresql":
                    onPostgreSql = true;
                    break;
                case "sqlite":
                    onSqlite = true;
                    break;
                default:
                    return new SaidDatabases(TargetDatabase.Every, DatabasesProblem.Unrecognized);
            }
        }

        return (onPostgreSql, onSqlite) switch
        {
            (true, false) => new SaidDatabases(TargetDatabase.PostgreSql, DatabasesProblem.None),
            (false, true) => new SaidDatabases(TargetDatabase.Sqlite, DatabasesProblem.None),
            (true, true) => new SaidDatabases(TargetDatabase.Every, DatabasesProblem.None),
            _ => new SaidDatabases(TargetDatabase.Every, DatabasesProblem.Missing),
        };
    }
}
