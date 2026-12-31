namespace Goodb.SourceGeneration.Parsing;

/// <summary>When the database checks a foreign key (097).</summary>
internal enum ForeignKeyCheckTime
{
    /// <summary>The default of the databases: at the end of each statement.</summary>
    Statement,

    /// <summary><c>@checked_at(commit)</c>: <c>DEFERRABLE INITIALLY DEFERRED</c>.</summary>
    Commit,
}

/// <summary>The words accepted by <c>@checked_at(…)</c> (097).</summary>
internal static class CheckTimeWords
{
    public const string Commit = "commit";
}
