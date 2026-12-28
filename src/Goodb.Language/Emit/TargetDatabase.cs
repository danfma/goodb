namespace Goodb.SourceGeneration.Emit;

/// <summary>Where the schema of a project has to run (077).</summary>
internal enum TargetDatabase
{
    /// <summary>Default: PostgreSQL and SQLite.</summary>
    Every,

    /// <summary>PostgreSQL alone, so that what is said only for SQLite is not said.</summary>
    PostgreSql,

    /// <summary>The project says what there is not, which is an error; it is judged as <see cref="Every"/>.</summary>
    Unrecognized,
}

/// <summary>The build property <c>GoodbDatabase</c>.</summary>
internal static class TargetDatabases
{
    public const string PropertyName = "GoodbDatabase";

    /// <summary>Parses the value of the property; unset and empty are <see cref="TargetDatabase.Every"/>.</summary>
    public static TargetDatabase Parse(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            null or "" => TargetDatabase.Every,
            "postgresql" => TargetDatabase.PostgreSql,
            _ => TargetDatabase.Unrecognized,
        };

    public static bool IsPostgreSqlAlone(this TargetDatabase database) =>
        database == TargetDatabase.PostgreSql;
}
