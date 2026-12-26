using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A database that a unit cannot run on, and the function that has no name there (042).</summary>
internal sealed record UnavailableOn(string Database, string Function);

/// <summary>Gathers, while a unit is planned, the databases that have no name for a function it calls.</summary>
internal sealed class UnavailableFunctions
{
    private readonly List<UnavailableOn> _found = [];

    /// <summary>One entry for each database that the unit cannot run on, in the order of their names.</summary>
    public IReadOnlyList<UnavailableOn> Databases =>
        [
            .. _found
                .GroupBy(x => x.Database)
                .OrderBy(x => x.Key, System.StringComparer.Ordinal)
                .Select(x => x.First()),
        ];

    public void Called(DatabaseFunction function, string written)
    {
        _found.AddRange(
            new[] { DatabaseNames.PostgreSql, DatabaseNames.Sqlite }
                .Where(x => function.NameIn(x) is null)
                .Select(x => new UnavailableOn(x, written))
        );
    }
}
