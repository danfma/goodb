namespace Goodb.SourceGeneration.Parsing.Annotations;

/// <summary>What <c>language:</c> of a <c>@check</c> takes (061).</summary>
internal static class CheckLanguage
{
    public const string Argument = "language";
    public const string Goql = "goql";
    public const string Sql = "sql";

    /// <summary>What a condition in quotes that is no GoodbQL is told.</summary>
    public const string SqlNote = "If it is SQL, say so with language: \"sql\"";
}
