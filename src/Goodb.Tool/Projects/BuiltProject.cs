using System.Collections.Generic;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Tool.Projects;

/// <summary>What the build of a project left.</summary>
/// <param name="Project">The project.</param>
/// <param name="AssemblyPath">Its assembly.</param>
/// <param name="Dependencies">Every assembly it runs with, outside the framework.</param>
/// <param name="Database">The databases that it says its schema runs on (077).</param>
internal sealed record BuiltProject(
    ProjectFile Project,
    string AssemblyPath,
    IReadOnlyList<string> Dependencies,
    TargetDatabase Database
);
