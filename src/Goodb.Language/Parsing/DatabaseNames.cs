namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// The databases that <c>database::thing</c> names: what exists in one of them only, as <c>std::now()</c> belongs to
/// <c>std</c>. Neither word is reserved.
/// </summary>
internal static class DatabaseNames
{
    public const string PostgreSql = "postgres";
    public const string Sqlite = "sqlite";

    public static bool Has(string name) => name is PostgreSql or Sqlite;
}
