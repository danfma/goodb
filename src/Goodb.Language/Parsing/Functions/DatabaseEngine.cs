using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration.Parsing.Functions;

/// <summary>A database that a function can have a name in (042).</summary>
internal readonly record struct DatabaseEngine
{
    private DatabaseEngine(string prefix) => Prefix = prefix;

    public static DatabaseEngine PostgreSql { get; } = new(DatabaseNames.PostgreSql);

    public static DatabaseEngine Sqlite { get; } = new(DatabaseNames.Sqlite);

    public static IReadOnlyList<DatabaseEngine> All { get; } = [PostgreSql, Sqlite];

    /// <summary>The word in front of <c>::</c> that names it.</summary>
    public string Prefix { get; }

    public bool HasSchemas => this != Sqlite;

    /// <summary>The database that <paramref name="prefix"/> names, if any.</summary>
    public static DatabaseEngine? TryFrom(string prefix) =>
        All.Where(x => x.Prefix == prefix).Select(x => (DatabaseEngine?)x).FirstOrDefault();

    public static implicit operator string(DatabaseEngine self) => self.Prefix;
}
