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

    /// <summary>Goodb, with the value of <c>@default</c>, in the insert that leaves it out.</summary>
    Default,
}
