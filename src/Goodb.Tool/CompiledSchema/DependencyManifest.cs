using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Goodb.Tool.CompiledSchema;

/// <summary>
/// The <c>.deps.json</c> that a build writes beside an assembly: the packages as they were then, whatever the project
/// asks for now.
/// </summary>
internal static class DependencyManifest
{
    /// <summary>
    /// The version of the Goodb.Abstractions package that an assembly was built with; null when the build left no
    /// manifest, or it did not take Goodb.Abstractions from a package. Only a package has its whole version there: a
    /// file that is referred to has the numbers of its assembly.
    /// </summary>
    public static ReleaseVersion? AbstractionsOf(string assemblyPath)
    {
        var path = Path.ChangeExtension(assemblyPath, ".deps.json");

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var file = File.OpenRead(path);
            using var manifest = JsonDocument.Parse(file);

            var version = manifest
                .RootElement.GetProperty("libraries")
                .EnumerateObject()
                .Where(x => x.Value.GetProperty("type").ValueEquals("package"))
                .Select(x => x.Name.Split('/'))
                .Where(x =>
                    x is [var name, _]
                    && name.Equals(
                        ProjectLoadContext.Shared.Name,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .Select(x => x[1])
                .FirstOrDefault();

            return version is null ? null : ReleaseVersion.From(version);
        }
        catch (Exception exception)
            when (exception
                    is JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
                        or ArgumentException
                        or IOException
                        or UnauthorizedAccessException
            )
        {
            // Not a manifest that this tool can read: it says nothing about the version, and hides no other failure.
            return null;
        }
    }
}
