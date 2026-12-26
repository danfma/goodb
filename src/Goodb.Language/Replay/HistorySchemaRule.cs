using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The history of migrations has a database schema of its own (031, "History of a database"), so no module and no entity
/// of the files may have its tables there (ORM236). A build knows the default name of that schema only; who is given
/// another one looks again when it applies.
/// </summary>
internal static class HistorySchemaRule
{
    public const string DefaultSchema = "goodb";

    /// <summary>
    /// What a replay that found nothing else wrong has to be told: the first statement that does it. Also when a later
    /// one takes the tables away, for the migration that made them there stays.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        IReadOnlyList<ReplayStep> steps,
        IReadOnlyList<DiagnosticInfo> diagnostics,
        NamingConvention convention
    )
    {
        // A 'todo;' stops no statement from doing what it says, so it does not stop this rule.
        var step = diagnostics.Any(x => x.Descriptor != DiagnosticDescriptors.UndecidedChange)
            ? null
            : steps.FirstOrDefault(x => IsUsedBy(x.After, convention));

        if (step is null)
        {
            return [];
        }

        return
        [
            new DiagnosticInfo(
                DiagnosticDescriptors.StatementDoesNotFit,
                step.Statement.Location,
                new EquatableArray<string>([
                    $"the database schema '{DefaultSchema}' holds the history of migrations: no module or entity "
                        + "may have its tables there.",
                ])
            ),
        ];
    }

    private static bool IsUsedBy(SchemaState state, NamingConvention convention) =>
        state.Modules.Any(x =>
            EntityTables.SchemaOf(x, convention) == DefaultSchema
            || x.Entities.Any(y => y.SchemaOverride == DefaultSchema)
        );
}
