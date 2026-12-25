using System.IO;
using System.Runtime.CompilerServices;

namespace Goodb.SourceGeneration.Tests;

/// <summary>The folder of the repository whose tests these are.</summary>
internal static class RepositoryRoot
{
    public static string Path => Above();

    private static string Above([CallerFilePath] string thisFile = "") =>
        System.IO.Path.GetFullPath(
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(thisFile)!, "..", "..")
        );
}
