using Goodb.Migrations.Applying;

namespace Goodb.Tool.Databases;

/// <summary>Where the history of migrations is: the option <c>--history-schema</c>.</summary>
internal static class HistoryLocation
{
    /// <summary>Null for the default one.</summary>
    /// <exception cref="System.ArgumentException">The name is not one PostgreSQL keeps as it is.</exception>
    public static HistorySchema? Of(string? option) =>
        option is null ? null : HistorySchema.From(option);
}
