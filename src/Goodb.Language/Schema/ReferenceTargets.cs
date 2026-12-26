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
    private readonly Lazy<IReadOnlyDictionary<string, string>> _keyTypes;

    private ReferenceTargets(IReadOnlyList<EntityModel> entities)
    {
        Entities = entities;
        _keyTypes = new(() => EntityColumns.KeyTypes(entities));
    }

    public IReadOnlyList<EntityModel> Entities { get; }

    /// <summary>The type of the key of each entity that has one, by its name.</summary>
    public IReadOnlyDictionary<string, string> KeyTypes => _keyTypes.Value;

    /// <summary>The entity with a table that a reference reaches, or null.</summary>
    public EntityModel? Target(ReferenceModel reference) =>
        Entities.FirstOrDefault(x => !x.IsTemplate && x.Name == reference.TargetEntity);

    /// <summary>
    /// The columns of a to-one reference of <paramref name="owner"/>, each with what it holds, those that it shares with
    /// the owner included.
    /// </summary>
    public IReadOnlyList<ReferenceColumn> ColumnsOf(
        EntityModel owner,
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        KeyColumns.OfReference(
            owner,
            reference,
            Target(reference),
            x => x,
            (_, x) => Target(x),
            convention
        );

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

    public static ReferenceTargets Of(IReadOnlyList<EntityModel> entities) => new(entities);
}
