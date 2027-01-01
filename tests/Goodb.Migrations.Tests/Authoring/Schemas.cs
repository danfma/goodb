using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Tests.Authoring;

// Schemas written as texts, and what differs between them and what migrations give.
internal static class Schemas
{
    public static SchemaSource[] Sources(params string[] files) =>
        [.. files.Select((text, i) => new SchemaSource($"schema/f{i}.goql", text, "snake_case"))];

    public static DeclaredSchema Project(params string[] files) =>
        DeclaredSchema.Read(Sources(files), NamingConvention.SnakeCase);

    public static SchemaState Replayed(params string[] migrations) =>
        ReplayedFor(TargetDatabase.Every, migrations);

    private static SchemaState ReplayedFor(TargetDatabase target, params string[] migrations)
    {
        var result = MigrationReplay.Run(
            [
                .. migrations.Select(
                    (text, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m{i + 1}.goml", text)
                ),
            ],
            NamingConvention.SnakeCase,
            target
        );

        return result.Diagnostics.Count == 0
            ? result.Final
            : throw new InvalidOperationException(
                string.Join("\n", result.Diagnostics.Select(x => x.Message))
            );
    }

    /// <summary>The text that <c>create</c> gives, checked to replay over the migrations.</summary>
    public static string Created(IEnumerable<string> migrations, params string[] files) =>
        CreatedFor(TargetDatabase.Every, migrations, files);

    /// <summary><see cref="Created"/> for a project of the databases of <paramref name="target"/>.</summary>
    public static string CreatedFor(
        TargetDatabase target,
        IEnumerable<string> migrations,
        params string[] files
    )
    {
        var project = DeclaredSchema.Read(Sources(files), NamingConvention.SnakeCase, target);

        if (project.HasErrors)
        {
            throw new InvalidOperationException(
                string.Join("\n", project.Diagnostics.Select(x => x.Message))
            );
        }

        var before = migrations.ToList();

        // What 'create' would refuse is no history to plan over.
        var given = ReplayedFor(target, [.. before]);

        var plan = ClosedPlan.Of(
            [
                .. before.Select(
                    (x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m{i + 1}.goml", x)
                ),
            ],
            given,
            SchemaShape.Of(project.Modules, NamingConvention.SnakeCase, target),
            NamingConvention.SnakeCase,
            project.Extensions,
            target
        );

        if (plan.Refused.Count > 0)
        {
            throw new InvalidOperationException(
                string.Join("\n", plan.Refused.Select(x => x.Message))
            );
        }

        var text = plan.Text;

        var errors = MigrationReplay
            .Run(
                [
                    .. before
                        .Append(text)
                        .Select(
                            (x, i) =>
                                MigrationParser.Parse($"migrations/{i + 1:D4}_m{i + 1}.goml", x)
                        ),
                ],
                NamingConvention.SnakeCase,
                target
            )
            .Diagnostics.Where(x => x.Descriptor.Id != "ORM237")
            .Select(x => x.Message)
            .ToList();

        return errors.Count == 0
            ? text
            : throw new InvalidOperationException(text + string.Join("\n", errors));
    }

    public static SchemaDifference Difference(IEnumerable<string> migrations, params string[] files)
    {
        var project = Project(files);

        if (project.HasErrors)
        {
            throw new InvalidOperationException(
                string.Join("\n", project.Diagnostics.Select(x => x.Message))
            );
        }

        return SchemaDifference.Between(
            SchemaShape.Of(Replayed([.. migrations]).Modules, NamingConvention.SnakeCase),
            SchemaShape.Of(project.Modules, NamingConvention.SnakeCase),
            [.. project.Modules.Select(x => x.ModuleName)]
        );
    }
}
