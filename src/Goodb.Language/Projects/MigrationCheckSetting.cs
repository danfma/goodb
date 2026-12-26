using System;

namespace Goodb.SourceGeneration.Projects;

/// <summary>The build property <c>GoodbMigrationChecks</c>: whether the migrations and their lock are judged.</summary>
internal static class MigrationCheckSetting
{
    public const string PropertyName = "GoodbMigrationChecks";

    /// <summary>They are, unless the value is <c>false</c>.</summary>
    public static bool Parse(string? value) =>
        !string.Equals(value?.Trim(), "false", StringComparison.OrdinalIgnoreCase);
}
