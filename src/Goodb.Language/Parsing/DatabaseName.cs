using System.Collections.Generic;
using System.Linq;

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

    public static IReadOnlyList<DatabaseName> All { get; } = [PostgreSql, Sqlite];

    public string Value { get; }

    /// <summary>Whether what is in the database can stand in a schema of it.</summary>
    public bool HasSchemas => this != Sqlite;

    /// <summary>The database of that name, or <see langword="null"/> when there is none.</summary>
    public static DatabaseName? Named(string name) =>
        All.Where(x => x.Value == name).Select(x => (DatabaseName?)x).FirstOrDefault();

    /// <summary>Every name, as an error lists them.</summary>
    public static string Listed() => string.Join(" and ", All.Select(x => $"'{x.Value}'"));

    public static implicit operator string(DatabaseName self) => self.Value;
}
