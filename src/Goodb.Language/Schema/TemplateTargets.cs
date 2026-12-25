using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A declaration that has no table is the target of no member (012, 035).</summary>
internal static class TemplateTargets
{
    /// <summary>Why a member cannot be of a declaration of this kind, which has no table.</summary>
    public static DiagnosticInfo RefusedAsTarget(this EntityKind kind, ReferenceModel member) =>
        kind == EntityKind.Trait
            ? new(
                DiagnosticDescriptors.TraitAsType,
                member.TargetLocation,
                new EquatableArray<string>([
                    $"Member '{member.Name}' cannot be of type",
                    member.TypeName,
                ])
            )
            : new(
                DiagnosticDescriptors.AbstractReferenceTarget,
                member.TargetLocation,
                new EquatableArray<string>([member.Name, member.TypeName])
            );
}
