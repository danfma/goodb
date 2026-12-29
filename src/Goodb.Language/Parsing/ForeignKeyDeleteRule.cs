namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// What the database does to a referencing row when the row it refers to is deleted (048, 076, 084).
/// </summary>
internal enum ForeignKeyDeleteRule
{
    /// <summary>The default of the databases (<c>NO ACTION</c>): deleting a referenced row fails.</summary>
    None,

    /// <summary><c>@when_deleted(delete)</c> or <c>on_delete: "cascade"</c>: <c>ON DELETE CASCADE</c>.</summary>
    Delete,

    /// <summary><c>@when_deleted(null)</c> or <c>on_delete: "set_null"</c>: <c>ON DELETE SET NULL</c> (or <c>SET NULL (cols)</c> with shared parts).</summary>
    Null,

    /// <summary><c>on_delete: "restrict"</c> (076): <c>ON DELETE RESTRICT</c>.</summary>
    Restrict,
}

/// <summary>The words accepted by <c>@when_deleted(…)</c> (084).</summary>
internal static class DeleteRuleWords
{
    public const string Delete = "delete";
    public const string Null = "null";

    public static readonly IReadOnlyList<string> All = [Delete, Null];

    public static ForeignKeyDeleteRule? Named(string word) =>
        word switch
        {
            Delete => ForeignKeyDeleteRule.Delete,
            Null => ForeignKeyDeleteRule.Null,
            _ => null,
        };

    public static string WordOf(ForeignKeyDeleteRule rule) =>
        rule switch
        {
            ForeignKeyDeleteRule.Delete => Delete,
            ForeignKeyDeleteRule.Null => Null,
            _ => throw new System.ArgumentOutOfRangeException(
                nameof(rule),
                rule,
                "A delete rule is 'delete' or 'null'."
            ),
        };
}
