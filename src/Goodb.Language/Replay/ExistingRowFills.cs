using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Replay;

/// <summary>The <c>= value</c> of a member: what the rows that exist get.</summary>
internal static class ExistingRowFills
{
    /// <summary>The <c>= value</c> of a member that was added, altered or restored.</summary>
    public static void Apply(
        ReplayedMigration migration,
        ReplayedEntity entity,
        MigrationMember member
    )
    {
        if (member.Fill is not GivenFill { Value: var value })
        {
            return;
        }

        if (member.Parsed is not ValueMember { Property: var property })
        {
            migration.ReferenceFills[(entity, member.Name)] = value;

            return;
        }

        if (ProblemOf(entity.Name, property, value) is { } problem)
        {
            migration.Report(problem);
        }
    }

    /// <summary>What is wrong with a value for the rows of a member, by the rules of a <c>@default</c>.</summary>
    public static DiagnosticInfo? ProblemOf(
        string entity,
        PropertyModel property,
        MemberDefault value
    )
    {
        // The module declares a 'now' of its own, which the rows that exist are given no value of.
        if (value.Call is { } call)
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.InvalidDefault,
                value.Location,
                new EquatableArray<string>([
                    entity,
                    property.Name,
                    $"'{call.Written}' is a function of the module, and existing rows get a literal or the clock; write '{LanguageFunctions.Now.Qualified}()'",
                ])
            );
        }

        if (!value.IsNow)
        {
            return ConstraintArguments.DefaultProblem(property, value);
        }

        return property.DslType == "DateTime"
            ? null
            : new DiagnosticInfo(
                DiagnosticDescriptors.InvalidDefault,
                value.Location,
                new EquatableArray<string>([
                    entity,
                    property.Name,
                    $"'{MemberDefault.Clock}' is a 'DateTime', and this is a '{property.DslType}'",
                ])
            );
    }
}
