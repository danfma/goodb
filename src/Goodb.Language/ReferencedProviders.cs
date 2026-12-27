using System;
using System.Collections.Generic;
using System.Linq;

namespace Goodb.SourceGeneration;

/// <summary>What the providers that a project references say of where its units can run (059).</summary>
internal static class ReferencedProviders
{
    public const string Sqlite = "Goodb.Provider.Sqlite";

    public const string PostgreSql = "Goodb.Provider.PostgreSql";

    /// <summary>Whether they are the provider of SQLite and not that of PostgreSQL.</summary>
    /// <param name="references">The names of all the assemblies that the project references.</param>
    public static bool AreSqliteAlone(IEnumerable<string> references)
    {
        var names = new HashSet<string>(references, StringComparer.OrdinalIgnoreCase);

        return names.Contains(Sqlite) && !names.Contains(PostgreSql);
    }
}
