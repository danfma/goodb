namespace Goodb.Migrations.FunctionalTests.Tool;

/// <summary>
/// A temporary folder outside the repository that holds the projects of a user of Goodb, which refer to the assemblies
/// that the build of the repository left, so that building them writes nothing there.
/// </summary>
public sealed class UserSolution : IDisposable
{
    public const string Tasks = """
        module planner

        entity Task {
          id: Int @primary
          title: String
        }
        """;

    public const string TasksWithDone = """
        module planner

        entity Task {
          id: Int @primary
          title: String
          done: Bool?
        }
        """;

    public UserSolution()
    {
        Root = Path.Combine(Path.GetTempPath(), "goodb_tool_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    public void Write(string relativePath, string content)
    {
        var path = PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>
    /// An executable or a library named <paramref name="name"/> in its own folder. Its entry point leaves a file behind,
    /// so that a test can tell whether it ran.
    /// </summary>
    /// <param name="name">The name of the project and of its folder.</param>
    /// <param name="schema">The text of its schema; null for none.</param>
    /// <param name="executable">Whether it is a program.</param>
    /// <param name="framework">Its target framework.</param>
    /// <param name="references">Other projects of the solution that it refers to.</param>
    /// <param name="abstractions">
    /// The project that stands for Goodb.Abstractions; null for the built assembly. A test that gives the one of the
    /// repository has to build it into a folder of its own: the other tests run at the same time, and read what the
    /// build of the suite left.
    /// </param>
    /// <param name="accessibility">The value of <c>GoodbAccessibility</c>.</param>
    /// <param name="database">The value of <c>GoodbDatabase</c>; null to leave the property out.</param>
    public void AddProject(
        string name,
        string? schema,
        bool executable = true,
        string framework = "net10.0",
        IReadOnlyList<string>? references = null,
        string? abstractions = null,
        string? accessibility = null,
        string? database = null
    )
    {
        var projects = (references ?? []).Select(x => $"../{x}/{x}.csproj");

        var databaseLine = database is null
            ? string.Empty
            : $"\n    <GoodbDatabase>{database}</GoodbDatabase>";

        var abstractionsLine = abstractions is null
            ? $"<Reference Include=\"{Repository.AbstractionsAssembly}\" />"
            : $"<ProjectReference Include=\"{abstractions}\" />";

        Write(
            $"{name}/{name}.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>{framework}</TargetFramework>
                <OutputType>{(executable ? "Exe" : "Library")}</OutputType>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
                <GoodbAccessibility>{accessibility}</GoodbAccessibility>{databaseLine}
              </PropertyGroup>
              <ItemGroup>
                <CompilerVisibleProperty Include="RootNamespace" />
                <CompilerVisibleProperty Include="ProjectDir" />
                <CompilerVisibleProperty Include="GoodbAccessibility" />
                <CompilerVisibleProperty Include="GoodbDatabase" />
                <AdditionalFiles Include="schema/*.goql" />
              </ItemGroup>
              <ItemGroup>
                {abstractionsLine}
                <Analyzer Include="{Repository.GeneratorAssembly}" />
            {string.Concat(
                projects.Select(x => $"    <ProjectReference Include=\"{x}\" />\n")
            )}  </ItemGroup>
            </Project>
            """
        );

        if (executable)
        {
            Write(
                $"{name}/Program.cs",
                """System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "ran"), "");"""
            );
        }

        if (schema is not null)
        {
            Write($"{name}/schema/{name.ToLowerInvariant()}.goql", schema);
        }
    }

    /// <summary>Runs the tool of the repository from a folder of the solution.</summary>
    public Task<ProcessRun> GoodbAsync(string folder, params string[] arguments) =>
        ProcessRun.StartAsync("dotnet", PathOf(folder), [Repository.ToolAssembly, .. arguments]);

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
