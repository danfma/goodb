using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Applying;

/// <summary>What a foreign key says besides its columns, as a message about it writes it (084, 097).</summary>
internal static class ForeignKeyClauseText
{
    /// <param name="action">The action.</param>
    /// <param name="setNullColumns">The columns that <c>SET NULL</c> names; none for all of the key.</param>
    public static string OnDelete(
        DatabaseReferentialAction action,
        IReadOnlyList<string> setNullColumns
    ) =>
        action == DatabaseReferentialAction.SetNull && setNullColumns.Count > 0
            ? $"ON DELETE SET NULL ({string.Join(", ", setNullColumns)})"
            : $"ON DELETE {WordsOf(action)}";

    public static string OnUpdate(DatabaseReferentialAction action) =>
        $"ON UPDATE {WordsOf(action)}";

    public static string CheckedAt(ForeignKeyCheckTime time) =>
        time == ForeignKeyCheckTime.Commit
            ? SqlDialectRendererBase.CheckTimeClause(time).Trim()
            : "INITIALLY IMMEDIATE";

    private static string WordsOf(DatabaseReferentialAction action) =>
        action switch
        {
            DatabaseReferentialAction.Cascade => "CASCADE",
            DatabaseReferentialAction.SetNull => "SET NULL",
            DatabaseReferentialAction.SetDefault => "SET DEFAULT",
            DatabaseReferentialAction.Restrict => "RESTRICT",
            _ => "NO ACTION",
        };
}
