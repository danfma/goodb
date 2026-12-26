namespace Goodb.LanguageServer.Projects;

/// <summary>What a file is to the build of a project.</summary>
internal enum ProjectFileRole
{
    /// <summary>Entities and units, in a file <c>.goql</c>.</summary>
    Source,

    /// <summary>A migration, or the lock of the migrations.</summary>
    Migration,
}
