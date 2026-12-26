using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Functions;

namespace Goodb.Migrations.Status;

/// <summary>The functions of the database that the schema files of a project declare.</summary>
internal static class FunctionsOfProject
{
    /// <summary>
    /// None while the files are under no single naming convention, which is told by what looks for drift.
    /// </summary>
    public static IReadOnlyList<DeclaredFunction> Of(IReadOnlyList<SchemaSource> project)
    {
        if (ProjectConvention.Of(project) is not { } convention)
        {
            return [];
        }

        return
        [
            .. DeclaredSchema
                .Read(project, convention)
                .Functions.Select(x => new DeclaredFunction(x.Module, x.Function)),
        ];
    }
}
