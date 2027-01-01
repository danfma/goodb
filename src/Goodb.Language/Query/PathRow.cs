using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Query;

/// <summary>A row that a path has come to, from which it follows the next reference.</summary>
/// <param name="Alias">The alias of the row.</param>
/// <param name="IsRoot">Whether it is the row of <c>from</c>.</param>
/// <param name="MayBeAbsent">Whether the path may lead to no row here.</param>
internal readonly record struct PathRow(string Alias, bool IsRoot, bool MayBeAbsent)
{
    /// <summary>
    /// Whether the row is that of an inner <c>join</c>, which is there although the path to it is optional (120).
    /// </summary>
    public bool IsJoined { get; private init; }

    /// <summary>Whether the path may lead to no row after <paramref name="reference"/>.</summary>
    public bool MayLackRowAfter(ReferenceModel reference) => MayBeAbsent || !reference.IsRequired;

    /// <summary>
    /// The row that <paramref name="reference"/> is joined to. After <c>join b in j.backup</c>, <c>b.company</c> is joined
    /// by an inner join and <c>j.backup.company</c> by a left one: two joins, which do not share an alias.
    /// </summary>
    public PathRow Next(ReferenceModel reference) =>
        new(
            IsJoined && reference.IsRequired
                ? SourceAlias.OfOptionalPath(reference.Name, Alias)
                : SourceAlias.Of(reference.Name, Alias, IsRoot),
            IsRoot: false,
            MayLackRowAfter(reference)
        );

    /// <summary>The row of the <c>join</c> that followed <paramref name="reference"/>.</summary>
    public PathRow Next(ReferenceModel reference, RowSymbol joined)
    {
        var mayBeAbsent = MayLackRowAfter(reference);

        return new PathRow(joined.SqlAlias, IsRoot: false, mayBeAbsent)
        {
            IsJoined = mayBeAbsent && !joined.IsOptional,
        };
    }

    /// <summary>The row that a path begins at.</summary>
    public static PathRow Of(RowSymbol row) => new(row.SqlAlias, row.IsRoot, row.IsOptional);
}
