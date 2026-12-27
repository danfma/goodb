namespace Goodb.LanguageServer.Workspaces;

/// <summary>Has the client tell of the changes in folders that are not among those it has open.</summary>
internal interface IOutsideWatch
{
    /// <summary>The files of a project, and what comes and goes below its folder.</summary>
    void WatchProject(string folder);

    /// <summary>The files with what the projects below a folder share.</summary>
    void WatchSharedFiles(string folder);
}
