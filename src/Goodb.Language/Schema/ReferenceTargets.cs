using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// The entities that a reference may reach, with the types of their keys, which type the columns that refer to them.
/// Built once for all the tables whose references reach the same entities.
/// </summary>
internal sealed class ReferenceTargets
{
    private ReferenceTargets(IReadOnlyList<EntityModel> entities) => Entities = entities;

    // The columns of the references whose target no longer says them, by the member.
    private IReadOnlyDictionary<string, IReadOnlyList<ReferenceColumn>> Kept { get; init; } =
        new Dictionary<string, IReadOnlyList<ReferenceColumn>>();

    public IReadOnlyList<EntityModel> Entities { get; }

    /// <summary>The entity with a table that a reference reaches, or null.</summary>
    public EntityModel? Target(ReferenceModel reference) =>
        Entities.FirstOrDefault(x => !x.IsTemplate && reference.Means(x));

    /// <summary>The entity with a table that a <c>@foreign_key</c> reaches, or null (076).</summary>
    public EntityModel? Target(ForeignKeyModel key) =>
        Entities.FirstOrDefault(x => !x.IsTemplate && key.Means(x));

    /// <summary>
    /// The columns of a to-one reference of <paramref name="owner"/>, each with what it holds, those that it shares with
    /// the owner included.
    /// </summary>
    public IReadOnlyList<ReferenceColumn> ColumnsOf(
        EntityModel owner,
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        Kept.TryGetValue(reference.Name, out var kept)
            ? kept
            : KeyColumns.OfReference(
                owner,
                reference,
                Target(reference),
                x => x,
                (_, x) => Target(x),
                convention
            );

    /// <summary>The column lookup for references of <paramref name="owner"/>.</summary>
    public Func<ReferenceModel, IReadOnlyList<ReferenceColumn>> LookupFor(
        EntityModel owner,
        NamingConvention convention = NamingConvention.SnakeCase
    ) => reference => ColumnsOf(owner, reference, convention);

    /// <summary>What is wrong with the shared parts of a reference that reaches its target, or null.</summary>
    public SharedProblem? SharedProblemOf(
        EntityModel owner,
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        Target(reference) is { } referred
            ? KeyColumns.SharedProblemOf(
                owner,
                reference,
                referred,
                x => x,
                (_, x) => Target(x),
                convention
            )
            : null;

    /// <summary>The columns of the primary key of an entity, or why none can be held.</summary>
    public EntityKey KeyOf(EntityModel entity, NamingConvention convention) =>
        KeyColumns.Of(entity, x => x, (_, x) => Target(x), convention);

    /// <summary>
    /// The targets of the references of one kept entity, which have the columns that they had when it was kept.
    /// </summary>
    public static ReferenceTargets OfKept(
        IReadOnlyList<EntityModel> entities,
        IReadOnlyDictionary<string, IReadOnlyList<ReferenceColumn>> kept
    ) => new(entities) { Kept = kept };

    public static ReferenceTargets Of(IReadOnlyList<EntityModel> entities) => new(entities);
}
