using System.Reflection;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>Where the sources under test are, and the tool that the build left there.</summary>
public static class Repository
{
    public static string Root { get; } = Path.GetFullPath(Metadata("RepositoryRoot"));

    public static string Configuration { get; } = Metadata("Configuration");

    public static string ToolAssembly { get; } =
        Path.Combine(Root, "src", "Goodb.Tool", "bin", Configuration, "net10.0", "Goodb.Tool.dll");

    public static string Source(string project) =>
        Path.Combine(Root, "src", project, project + ".csproj");

    private static string Metadata(string key) =>
        typeof(Repository)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(x => x.Key == key)
            .Value!;
}
