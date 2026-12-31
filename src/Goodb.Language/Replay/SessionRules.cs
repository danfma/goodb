using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// What has to be true of session values and policies at every statement (041), and not only at the end of a file: the
/// SQL of a statement is made from the schema as it is there.
/// </summary>
internal static class SessionRules
{
    /// <summary>
    /// What is wrong with the session values of the database, a module at a time: two modules that read one setting change
    /// its type in two statements, and the SQL of each reads the setting as its own module says. That they agree in the
    /// end is a rule of the schema.
    /// </summary>
    public static List<DiagnosticInfo> ProblemsOfValues(ReplayedDatabase database) =>
        [
            .. database.Modules.SelectMany(x =>
                SessionResolution.Of([FileOf(x)], _ => ModuleNames.None).Problems.SelectMany(y => y)
            ),
        ];

    private static SessionFile FileOf(ReplayedModule module) =>
        new(
            module.Path + "/" + module.Order,
            module.Name,
            [.. module.Sessions.Select(x => x.Declaration)],
            []
        );

    /// <summary>What is wrong with what an entity of those values reads of the session.</summary>
    public static List<DiagnosticInfo> ProblemsOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions,
        TargetDatabase database
    )
    {
        var unknown = entity
            .Properties.Where(x =>
                x.Default?.Session is { } read && sessions.All(y => y.Name != read)
            )
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.UnknownSessionValue,
                x.Default!.Location,
                new EquatableArray<string>([x.Default.Session!, "the module at this statement"])
            ));

        return
        [
            .. unknown,
            .. PolicyRules.Problems(entity, targets, convention, sessions, database),
            .. database.IsSqliteAlone() ? [] : PolicyRules.NameClashes(entity, convention),
        ];
    }
}
