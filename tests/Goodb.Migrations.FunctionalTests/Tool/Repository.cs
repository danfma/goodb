using System.Reflection;

namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>Where the sources under test are, and the tool that the build left there.</summary>
public static class Repository
{
    public static string Root { get; } = Path.GetFullPath(Metadata("RepositoryRoot"));

    public static string Configuration { get; } = Metadata("Configuration");

    public static string ToolAssembly { get; } = Assembly("Goodb.Tool", "net10.0");

    public static string AbstractionsAssembly { get; } = Assembly("Goodb.Abstractions", "net10.0");

    public static string GeneratorAssembly { get; } =
        Assembly("Goodb.SourceGeneration", "netstandard2.0");

    /// <summary>What the packages give to the build of a project.</summary>
    public static string GeneratorTargets { get; } =
        Path.Combine(
            Root,
            "src",
            "Goodb.SourceGeneration",
            "build",
            "Goodb.SourceGeneration.targets"
        );

    public static string Source(string project) =>
        Path.Combine(Root, "src", project, project + ".csproj");

    private static string Assembly(string project, string framework) =>
        Path.Combine(Root, "src", project, "bin", Configuration, framework, project + ".dll");

    private static string Metadata(string key) =>
        typeof(Repository)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(x => x.Key == key)
            .Value!;
}
