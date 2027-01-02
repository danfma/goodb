namespace Goodb.SourceGeneration.Parsing;

/// <summary>Who writes a member when a command does not, as its annotation says (029).</summary>
internal enum MemberFill
{
    /// <summary>Nobody: an insert has to give it, unless it is optional.</summary>
    None,

    /// <summary>The database, at the insert (<c>@generated</c>).</summary>
    Database,

    /// <summary>Goodb, which counts it (<c>@concurrency</c>).</summary>
    Version,

    /// <summary>
    /// The value of <c>@default</c>, for an insert that leaves the member out. The <c>DEFAULT</c> of the table fills it (125),
    /// and Goodb writes it where the table has none or the statement has to know it first.
    /// </summary>
    Default,
}
