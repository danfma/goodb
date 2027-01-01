using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Units;

namespace Goodb.SourceGeneration.Command;

/// <summary>What the method of a mutation is made of, with a <c>with</c> block or without.</summary>
internal static class MutationMethods
{
    internal static SourceWriter Open(PlannedMutation mutation, SqlTexts texts) =>
        new SourceWriter
        {
            Texts = texts,
            Unit = Naming.ToPascalCase(mutation.Terminal.Command.Name),
        }.Open(UnitSignature.Of(mutation));

    internal static void Require(
        SourceWriter w,
        IReadOnlyList<PlannedCommand> steps,
        IReadOnlyList<PolicedEntity> policed
    ) =>
        SessionRequirements.Write(
            w,
            [
                .. steps.Select(x => (x.Statement, x.Binds)),
                .. steps
                    .Where(x => x.Kept is not null)
                    .Select(x => (x.Kept!.Statement, x.Kept.Binds)),
                // A table of a collection (048) has a policy of its own, and binds no value of the session.
                .. steps
                    .SelectMany(x => x.Collections)
                    .SelectMany(x => x.Statements)
                    .Select(x => (x.Statement, (IReadOnlyList<SqlBind>)[])),
            ],
            policed,
            UnitWriter.SessionName
        );

    internal static void RequireTimeZones(SourceWriter w, IReadOnlyList<PlannedCommand> steps) =>
        TimeZoneGuards.Write(
            w,
            [
                .. steps.Select(x => x.Binds),
                .. steps.Where(x => x.Kept is not null).Select(x => x.Kept!.Binds),
            ]
        );

    // Null when no row came back.
    internal static string RowOrNull(string query, string cancellationToken) =>
        $"await {UnitWriter.SessionName}.QuerySingleOrDefaultAsync({query}, {cancellationToken}).ConfigureAwait(false)";
}
