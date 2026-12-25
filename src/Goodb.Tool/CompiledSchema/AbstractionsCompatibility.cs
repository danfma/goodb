using System.IO;
using System.Linq;
using System.Reflection;
using Goodb.Abstractions.Migrations;
using Goodb.Tool.CommandLine;
using Goodb.Tool.Projects;

namespace Goodb.Tool.CompiledSchema;

/// <summary>A project and the tool have to be of one version of Goodb.Abstractions.</summary>
internal static class AbstractionsCompatibility
{
    // The copy the project would run with: two previews of one version have the same numbers in their assemblies.
    public static void RequireSameRelease(BuiltProject built)
    {
        var copy = built.Dependencies.FirstOrDefault(x =>
            Path.GetFileNameWithoutExtension(x) == ProjectLoadContext.Shared.Name
        );

        if (copy is null)
        {
            return;
        }

        var other = ReleaseVersion.OfFile(copy);
        var own = ReleaseVersion.Of(typeof(SchemaSnapshotRegistry).Assembly);

        if (other != own)
        {
            throw OtherVersion(built.Project.Name, other, own);
        }
    }

    // An assembly may have been built against other numbers than the copy it runs with.
    public static void RequireSameNumbers(Assembly assembly)
    {
        var other = assembly
            .GetReferencedAssemblies()
            .FirstOrDefault(x =>
                x.Name == ProjectLoadContext.Shared.Name
                && x.Version != ProjectLoadContext.Shared.Version
            );

        if (other is not null)
        {
            throw OtherVersion(
                assembly.GetName().Name!,
                $"{other.Version}",
                $"{ProjectLoadContext.Shared.Version}"
            );
        }
    }

    private static CommandFailedException OtherVersion(
        string builtName,
        string other,
        string own
    ) =>
        new(
            $"'{builtName}' was built against Goodb.Abstractions {other}, and this tool has {own}. "
                + "Use a tool and packages of the same version."
        );
}
