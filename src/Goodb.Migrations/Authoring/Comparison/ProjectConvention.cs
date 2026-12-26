using Goodb.Abstractions.Migrations;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Migrations.Authoring.Comparison;

/// <summary>The naming convention that the schema files of a project are under.</summary>
internal static class ProjectConvention
{
    /// <summary>
    /// Null when they are under more than one, or under one that is none; without files there is none to disagree
    /// about.
    /// </summary>
    public static NamingConvention? Of(IReadOnlyList<SchemaSource> project) =>
        project.Select(x => x.NamingConvention).Distinct().ToList() switch
        {
            [] => NamingConvention.SnakeCase,
            [var one] => NamingConventions.FromWritten(one),
            _ => null,
        };
}
