using System.Collections.Generic;

namespace Goodb.Tool.Projects;

/// <summary>What the build of a project left.</summary>
/// <param name="Project">The project.</param>
/// <param name="AssemblyPath">Its assembly.</param>
/// <param name="Dependencies">Every assembly it runs with, outside the framework.</param>
internal sealed record BuiltProject(
    ProjectFile Project,
    string AssemblyPath,
    IReadOnlyList<string> Dependencies
);
