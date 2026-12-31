using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A database that a unit cannot run on, and the function that has no name there (042).</summary>
internal sealed record UnavailableOn(DatabaseName Database, string Function)
{
    /// <summary>The member whose <c>@default</c> makes the call, or null for a call that is written.</summary>
    public string? Member { get; init; }
}

/// <summary>Gathers, while a unit is planned, what the functions that it calls say of it.</summary>
internal sealed class CalledFunctions
{
    private readonly List<UnavailableOn> _found = [];

    /// <summary>
    /// Whether it needs a declaration that was refused, of a function it calls, or that is not there, of a session
    /// value it binds by default: that is reported there, and the unit has no plan.
    /// </summary>
    public bool AnyWasRefused { get; private set; }

    /// <summary>One entry for each database that the unit cannot run on, in the order of their names.</summary>
    public IReadOnlyList<UnavailableOn> Unavailable =>
        [
            .. _found
                .GroupBy(x => x.Database)
                .OrderBy(x => x.Key.Value, System.StringComparer.Ordinal)
                .Select(x => x.First()),
        ];

    public void AddRefused() => AnyWasRefused = true;

    /// <summary>Adds what a function that is written in GoodbQL calls (103), whatever its calls read of it.</summary>
    public void Add(IReadOnlyList<UnavailableOn> unavailable) => _found.AddRange(unavailable);

    public void Add(DatabaseFunction function, string written, string? member = null)
    {
        _found.AddRange(
            DatabaseName
                .All.Where(x => function.NameIn(x) is null)
                .Select(x => new UnavailableOn(x, written) { Member = member })
        );
    }
}
