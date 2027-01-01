using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Expressions;

/// <summary>A database that a unit cannot run on, and the function that has no name there (042).</summary>
internal sealed record UnavailableOn(DatabaseName Database, string Function)
{
    /// <summary>The member whose <c>@default</c> makes the call, or null for a call that is written.</summary>
    public string? Member { get; init; }
}

/// <summary>A computed member (106) that is read, and where it is named.</summary>
internal sealed record ReadMember(LocationInfo Location, FunctionInModule Member);

/// <summary>Gathers, while a unit is planned, what the functions that it calls say of it.</summary>
internal sealed class CalledFunctions
{
    private readonly List<UnavailableOn> _found = [];
    private readonly List<ReadMember> _members = [];
    private readonly HashSet<LocationInfo> _places = [];
    private readonly HashSet<LocationInfo> _asked = [];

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

    /// <summary>The computed members that are read, in the order in which they are (106).</summary>
    public IReadOnlyList<ReadMember> Members => _members;

    /// <summary>The members that the unit was found to read when it was planned before.</summary>
    public IReadOnlyList<ReadMember> Known { get; init; } = [];

    /// <summary>
    /// Whether a name that was asked for before anything told its type is the one of a computed member (106), so that the
    /// unit has to be planned again with what is known now.
    /// </summary>
    public bool WasAskedTooSoon => _asked.Overlaps(_places);

    /// <summary>Adds a member where it is found, which may be before its value is refused; a place counts once.</summary>
    public void AddMember(ReadMember member)
    {
        if (_places.Add(member.Location))
        {
            _members.Add(member);
        }
    }

    /// <summary>
    /// The member that is read at the place, or null where it is a column, a field of a query or a part of the value, as far
    /// as it is known. A place of which nothing is known is remembered as asked, for <see cref="WasAskedTooSoon"/>.
    /// </summary>
    public FunctionInModule? AskMemberAt(LocationInfo location)
    {
        if (Known.FirstOrDefault(x => x.Location == location) is { } known)
        {
            return known.Member;
        }

        _asked.Add(location);

        return null;
    }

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
