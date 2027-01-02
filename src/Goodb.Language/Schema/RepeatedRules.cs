using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// A rule that repeats another one of its entity (#473): the two are one constraint or index in the database, so one of them
/// is a mistake. It is asked of a project alone, as a migration that landed is not edited.
/// </summary>
/// <remarks>
/// Rules are compared as they are written, and two that differ in <c>name:</c> are two on purpose. Two that have one written
/// name are told of by <see cref="RelationNames"/>.
/// </remarks>
internal static class RepeatedRules
{
    private const string Check = "check";
    private const string Primary = "primary";

    public static IEnumerable<DiagnosticInfo> Problems(IEnumerable<EntityModel> entities) =>
        // Each entity of the file that inherits a pair finds it again, and it reads the same there.
        entities.SelectMany(Of).Distinct();

    private static IEnumerable<DiagnosticInfo> Of(EntityModel entity) =>
        WrittenRules(entity)
            .GroupBy(x => x.Text, System.StringComparer.Ordinal)
            .SelectMany(x => x.Skip(1), (same, repeat) => Problem(repeat, same.First()));

    private static DiagnosticInfo Problem(WrittenRule repeat, WrittenRule first) =>
        new(
            DiagnosticDescriptors.RepeatedRule,
            repeat.Location,
            new EquatableArray<string>([
                repeat.Said,
                $"{first.Location.FilePath}({first.Location.LineSpan.Start.Line + 1})",
            ])
        );

    private static IEnumerable<WrittenRule> WrittenRules(EntityModel entity) =>
        entity
            .Properties.SelectMany(x => x.Constraints, (member, x) => OfMember(x, member.Name))
            .Concat(entity.Constraints.Select(x => OfEntity(x, string.Join(",", x.Targets))))
            .Concat(entity.Indexes.Select(OfIndex))
            .OfType<WrittenRule>();

    // A check of a member has a name of its own, and its other constraints are written once (ORM107, ORM623).
    private static WrittenRule? OfMember(ConstraintModel constraint, string member) =>
        constraint switch
        {
            { Kind: ConstraintKind.Check, Scalar: null } => OfEntity(constraint, $"@{member}"),
            { Kind: ConstraintKind.Unique, Scalar: null } => OfEntity(constraint, member),
            _ => null,
        };

    private static WrittenRule? OfEntity(ConstraintModel constraint, string about)
    {
        var name = constraint.Kind switch
        {
            ConstraintKind.Unique => AnnotationCatalog.Unique,
            ConstraintKind.Check => Check,
            _ => null,
        };

        return name is null || constraint.SqlName is not null || !IsComparable(constraint.Check)
            ? null
            : new WrittenRule(
                Joined(
                    name,
                    about,
                    constraint.Database?.Value,
                    TextOf(constraint.Check),
                    constraint.Sql?.Value,
                    constraint.IsAcrossTenants.ToString()
                ),
                RuleNaming.Quoted(constraint.IsNamedAsRule, name),
                constraint.Location
            );
    }

    private static WrittenRule? OfIndex(IndexModel index)
    {
        // The name of an index over a computed member is derived, and not written.
        if (index is { SqlName: not null, IsNameDerived: false } || !IsComparable(index.Where))
        {
            return null;
        }

        var name =
            index.IsNoOverlap ? AnnotationCatalog.NoOverlap
            : index.IsPrimary ? Primary
            : index.IsUnique ? AnnotationCatalog.Unique
            : AnnotationCatalog.Index;

        return new WrittenRule(
            Joined(
                $"{name} of an index",
                string.Join(
                    ",",
                    index.Members.Select(x => x.Descending ? $"{x.Name} desc" : x.Name)
                ),
                string.Join(",", index.Include.Select(x => x.Name)),
                index.Method,
                $"{index.IsPostgreSqlOnly}{index.AreNullsSame}{index.IncludesEnd}{index.IsAcrossTenants}",
                TextOf(index.Where),
                index.Sql?.Value
            ),
            RuleNaming.Quoted(index.IsNamedAsRule, name),
            index.Location
        );
    }

    private static bool IsComparable(Expression? condition) =>
        condition is null || ExpressionText.IsWritable(condition);

    private static string? TextOf(Expression? condition) =>
        condition is null ? null : ExpressionText.Of(condition);

    private static string Joined(params string?[] parts) => string.Join("\n", parts);

    // A rule without a written name.
    private sealed record WrittenRule(string Text, string Said, LocationInfo Location);
}
