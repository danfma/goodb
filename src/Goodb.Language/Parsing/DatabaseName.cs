namespace Goodb.SourceGeneration.Parsing;

/// <summary>
/// A database that <c>database::thing</c> names: what exists in that one only, as <c>std::now()</c> belongs to
/// <c>std</c>. Its word is not reserved.
/// </summary>
internal readonly record struct DatabaseName
{
    private DatabaseName(string value) => Value = value;

    public static DatabaseName PostgreSql { get; } = new("postgres");

    public static DatabaseName Sqlite { get; } = new("sqlite");

    public string Value { get; }

    /// <summary>The database of that name, or <see langword="null"/> when there is none.</summary>
    public static DatabaseName? Named(string name) =>
        name == PostgreSql.Value ? PostgreSql
        : name == Sqlite.Value ? Sqlite
        : null;

    /// <summary>Every name, as an error lists them.</summary>
    public static string Listed() => $"'{PostgreSql.Value}' and '{Sqlite.Value}'";

    public static implicit operator string(DatabaseName self) => self.Value;
}
