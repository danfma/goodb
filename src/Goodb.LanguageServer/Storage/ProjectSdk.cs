using System.Text.RegularExpressions;

namespace Goodb.LanguageServer.Storage;

/// <summary>What the SDK that a project file names says of its files.</summary>
internal static partial class ProjectSdk
{
    /// <summary>Whether the SDK brings the static web assets, which exclude the folders of front-end packages.</summary>
    /// <param name="projectText">The project file.</param>
    public static bool HasWebAssets(string projectText) =>
        WebSdk().IsMatch(XmlComments.RemovedFrom(projectText));

    // As an attribute of the project or of an import, or as the name of an <Sdk>; a version may follow it.
    [GeneratedRegex(
        """(Sdk|Name)\s*=\s*"[^"]*Microsoft\.NET\.Sdk\.(Web|Razor|BlazorWebAssembly)[;/"]"""
    )]
    private static partial Regex WebSdk();
}
