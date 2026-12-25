using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.SourceGeneration.Parsing;

/// <summary>What a declaration of members is.</summary>
internal enum EntityKind
{
    /// <summary><c>entity</c>: a table and a type.</summary>
    Concrete,

    /// <summary><c>abstract entity</c>: what others inherit from (012).</summary>
    Abstract,

    /// <summary><c>trait</c>: members that others reuse (035).</summary>
    Trait,
}

/// <summary>Where an abstract entity and a trait differ; in everything else they are one declaration of members.</summary>
internal static class EntityKinds
{
    /// <summary>What a message calls a declaration of this kind.</summary>
    public static string Noun(this EntityKind kind) =>
        kind switch
        {
            EntityKind.Abstract => "abstract entity",
            EntityKind.Trait => "trait",
            _ => "entity",
        };

    /// <summary>What an annotation on a declaration of this kind is on.</summary>
    public static DeclarationKind Declaration(this EntityKind kind) =>
        kind switch
        {
            EntityKind.Abstract => DeclarationKind.AbstractEntity,
            EntityKind.Trait => DeclarationKind.Trait,
            _ => DeclarationKind.Entity,
        };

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

    /// <summary>A trait is no entity, so it extends traits alone.</summary>
    public static bool MayExtend(this EntityKind kind, EntityKind extended) =>
        kind != EntityKind.Trait || extended == EntityKind.Trait;

    /// <summary>
    /// Whether what a declaration of this kind brings is taken once, however many ways lead to it. An abstract entity
    /// reached twice stays a conflict (012).
    /// </summary>
    public static bool CountsOnce(this EntityKind kind) => kind == EntityKind.Trait;
}
