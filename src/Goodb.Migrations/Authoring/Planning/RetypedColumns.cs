using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Planning;

/// <summary>
/// The columns that the <c>declare</c> of a planned migration gives another type, the copies among them: those of
/// references, of collection tables, and of what refers to these. Nothing but the person's SQL changes them.
/// </summary>
internal static class RetypedColumns
{
    /// <param name="steps">The replay of the migrations, the planned one last.</param>
    /// <param name="planned">The path of the planned one.</param>
    /// <param name="convention">The naming convention of the project.</param>
    /// <param name="target">The databases that the project says its schema runs on (077).</param>
    /// <returns>
    /// A line for each column and database, as <c>postgres: "app"."visit"."room_code" varchar(8)</c>.
    /// </returns>
    public static IReadOnlyList<string> Of(
        IReadOnlyList<ReplayStep> steps,
        string planned,
        NamingConvention convention,
        TargetDatabase target
    )
    {
        var ofPlan = steps.Where(x => x.File.Path == planned).ToList();
        var at = ofPlan.FindIndex(x => x.Statement is Declare);

        if (at < 0)
        {
            return [];
        }

        var declared = RetypedColumn.AtStep(ofPlan, at, convention, target);

        // What an external key gave another type before the 'declare' is for its SQL to change too.
        var stated = UnfollowedColumns
            .Of(ofPlan, convention, target)
            .Where(x =>
                declared.All(y =>
                    y.Table.Id != x.Table.Id
                    || y.Pair.Before.Definition.Name != x.Pair.After.Definition.Name
                )
            );

        IReadOnlyList<RetypedColumn> columns = [.. stated, .. declared];

        return LinesOf(columns, target);
    }

    /// <summary>A line for each of the columns and database in which its type is another.</summary>
    public static IReadOnlyList<string> LinesOf(
        IReadOnlyList<RetypedColumn> columns,
        TargetDatabase target
    ) =>
        [
            .. DialectRenderers
                .Of(target)
                .SelectMany(renderer =>
                    columns.Where(x => x.IsAnotherIn(renderer)).Select(x => x.LineFor(renderer))
                ),
        ];
}
