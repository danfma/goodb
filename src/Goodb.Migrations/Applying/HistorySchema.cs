using System.Text;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The database schema of the history of migrations: one of its own, so that no search path, role or module decides
/// where the history is. Two applications in one database give it two names.
/// </summary>
internal readonly record struct HistorySchema
{
    // PostgreSQL cuts a longer name, and the lookup by name would then not find what it made.
    private const int LongestName = 63;

    private HistorySchema(string name) => Name = name;

    public string Name { get; }

    public static HistorySchema Default { get; } = new(HistorySchemaRule.DefaultSchema);

    /// <exception cref="ArgumentException">The name is not one PostgreSQL keeps as it is.</exception>
    public static HistorySchema From(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var isKept =
            Encoding.UTF8.GetByteCount(name) <= LongestName
            && !name.Contains('\0')
            && !name.StartsWith("pg_", StringComparison.Ordinal);

        return isKept
            ? new HistorySchema(name)
            : throw new ArgumentException($"'{name}' is no name for the schema of the history.");
    }

    public static implicit operator string(HistorySchema self) => self.Name;
}
