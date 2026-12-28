using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Functions;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Migrations.Status;

/// <summary>The functions of the database that the schema files of a project declare.</summary>
internal static class FunctionsOfProject
{
    /// <summary>
    /// Null when the files cannot be read as one schema: what looks for drift says why.
    /// </summary>
    public static IReadOnlyList<DeclaredFunction>? Of(
        IReadOnlyList<SchemaSource> project,
        TargetDatabase target
    )
    {
        if (ProjectConvention.Of(project) is not { } convention)
        {
            return null;
        }

        var declared = DeclaredSchema.Read(project, convention, target);

        return declared.Diagnostics.Any(x => x.IsError)
            ? null
            : [.. declared.Functions.Select(x => new DeclaredFunction(x.Module, x.Function))];
    }
}
