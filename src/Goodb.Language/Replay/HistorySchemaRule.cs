using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The history of migrations has a database schema of its own (031, "History of a database"), so no module and no entity
/// of the files may have its tables there (ORM236). A build knows the default name of that schema only; who is given
/// another one looks again when it applies.
/// </summary>
internal static class HistorySchemaRule
{
    public const string DefaultSchema = "goodb";

    /// <summary>What is said of the schema, here and by who applies with another one.</summary>
    public const string Holds = "holds the history of migrations";

    /// <summary>
    /// Whether one of these, which a statement put somewhere, has its tables there. Only they are looked at, so that the
    /// rule costs what the statements touch and not the schema after each of them.
    /// </summary>
    public static bool IsBrokenBy(
        ReplayedDatabase database,
        IReadOnlyList<ReplayedModule> modules,
        IReadOnlyList<ReplayedEntity> entities
    ) =>
        modules.Any(x =>
            database.Module(x.Name) == x
            && x.KeptSince is null
            && database.SchemaOf(x) == DefaultSchema
        )
        || entities.Any(x =>
            !x.IsDropped
            && !x.IsKept
            && x.Module.KeptSince is null
            && x.Model.SchemaOverride == DefaultSchema
        );

    /// <summary>
    /// What a replay that found nothing else wrong has to be told of the first statement that did it. Also when a later
    /// one takes the tables away, for the migration that made them there stays.
    /// </summary>
    public static IEnumerable<DiagnosticInfo> Problems(
        ChangeStatement? first,
        IReadOnlyList<DiagnosticInfo> diagnostics,
        TargetDatabase target
    )
    {
        // SQLite has no schemas: the history is the table 'goodb_migration_history' there, which no table of a schema
        // 'goodb' is named like (095).
        if (target.IsSqliteAlone())
        {
            return [];
        }

        // A 'todo;' stops no statement from doing what it says, so it does not stop this rule.
        if (first is null || diagnostics.Any(x => x.IsErrorBesidesTodo))
        {
            return [];
        }

        return
        [
            new DiagnosticInfo(
                DiagnosticDescriptors.StatementDoesNotFit,
                first.Location,
                new EquatableArray<string>([
                    $"the database schema '{DefaultSchema}' {Holds}: no module or entity "
                        + "may have its tables there.",
                ])
            ),
        ];
    }
}
