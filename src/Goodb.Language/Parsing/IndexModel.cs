using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>A member of an index, as written.</summary>
/// <param name="Name">The member.</param>
/// <param name="Descending">Whether <c>desc</c> follows it.</param>
/// <param name="Location">Where it stands.</param>
internal sealed record IndexMember(string Name, bool Descending, LocationInfo Location);

/// <summary>
/// A declared index (063): <c>@index</c>, <c>@postgres::index</c>, or a <c>@unique</c> with <c>where:</c>, which is a
/// partial unique index and no constraint. It never changes what the model means: nothing that reads a key sees it.
/// </summary>
/// <param name="Members">The members, in the order of the index.</param>
/// <param name="IsUnique">Whether no two rows that the condition takes may share the members.</param>
/// <param name="Where">The condition of the rows that are in it, in GoodbQL, or null.</param>
/// <param name="SqlName">The name of <c>name:</c>, or null for the derived one.</param>
/// <param name="Location">Where the annotation is named.</param>
internal sealed record IndexModel(
    EquatableArray<IndexMember> Members,
    bool IsUnique,
    Expression? Where,
    string? SqlName,
    LocationInfo Location
)
{
    /// <summary>The condition that is written in SQL, or null.</summary>
    public CheckSql? Sql { get; init; }

    /// <summary>Whether it was written <c>@postgres::index</c>, which SQLite creates nothing for.</summary>
    public bool IsPostgreSqlOnly { get; init; }

    /// <summary>The access method of <c>using:</c>, as written.</summary>
    public string? Method { get; init; }

    /// <summary>The members of <c>include:</c>.</summary>
    public EquatableArray<IndexMember> Include { get; init; } = new([]);

    /// <summary>Whether a message names it without <c>@</c>, as a rule of an entity is written (085).</summary>
    public bool IsNamedAsRule { get; init; }

    /// <summary>The trait that declares it, or null (035).</summary>
    public string? Trait { get; init; }

    /// <summary>
    /// The names of the members, of the key and of <c>include:</c>, and those that a condition of GoodbQL reads: SQL is
    /// not read.
    /// </summary>
    public IEnumerable<string> NamedMembers =>
        Members
            .Select(x => x.Name)
            .Concat(Include.Select(x => x.Name))
            .Concat(
                Where?.DescendantsAndSelf().OfType<NameExpression>().Select(x => x.Segments[0].Text)
                    ?? []
            );
}
