using System.IO;
using System.Runtime.CompilerServices;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The folder of the repository whose tests these are.</summary>
internal static class RepositoryRoot
{
    public static string Folder => Above();

    private static string Above([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
}
