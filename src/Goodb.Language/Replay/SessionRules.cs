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
    /// <summary>What is wrong with the session values of the database.</summary>
    public static List<DiagnosticInfo> ProblemsOfValues(ReplayedDatabase database)
    {
        var files = database
            .Modules.Select(x => new SessionFile(
                x.Path + "/" + x.Order,
                x.Name,
                [.. x.Sessions.Select(y => y.Declaration)],
                []
            ))
            .ToList();

        var (_, problems) = SessionResolution.Of(files, _ => ModuleNames.None);

        return problems.SelectMany(x => x).ToList();
    }

    /// <summary>What is wrong with what an entity of those values reads of the session.</summary>
    public static List<DiagnosticInfo> ProblemsOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention,
        IReadOnlyList<SessionValueModel> sessions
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

        return [.. unknown, .. PolicyRules.Problems(entity, targets, convention, sessions)];
    }
}
