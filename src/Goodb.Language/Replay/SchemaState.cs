using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The schema that the migrations give (specs/031), at one point of them. The <c>SchemaOverride</c> of an entity is the
/// one of its own <c>@table</c>: that of its module is <c>ModuleSchema</c>.
/// </summary>
/// <param name="Modules">What is live, in the order created. Nothing kept is in it, and nothing kept has a foreign key.</param>
/// <param name="Columns">The members that left an entity and keep their column, the entity kept or not.</param>
/// <param name="Entities">The kept entities. Their module may be kept or live.</param>
/// <param name="KeptModules">The kept modules.</param>
internal sealed record SchemaState(
    IReadOnlyList<SchemaModel> Modules,
    IReadOnlyList<KeptColumn> Columns,
    IReadOnlyList<KeptEntity> Entities,
    IReadOnlyList<KeptModule> KeptModules
)
{
    public static SchemaState Empty { get; } = new([], [], [], []);

    /// <summary>
    /// What tells each live entity from another of the same name: the same through every rename and move, so that two
    /// states can be compared.
    /// </summary>
    public IReadOnlyList<EntityIdentity> Identities { get; init; } = [];
}

/// <summary>A live entity, by its qualified name, and what it is from state to state.</summary>
internal sealed record EntityIdentity(string Module, string Entity, int Id);

/// <summary>A module that was kept.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Schema">The database schema that <c>@schema</c> gave it, or none.</param>
/// <param name="Since">The migration that kept it.</param>
internal sealed record KeptModule(string Name, string? Schema, string Since)
{
    /// <summary>Its session values (041), which the policies of its kept tables go on reading.</summary>
    public EquatableArray<SessionValueModel> Sessions { get; init; } = new([]);
}

/// <summary>A column that stays in the database, nullable and without a foreign key.</summary>
/// <param name="Module">The module of its entity.</param>
/// <param name="Entity">Its entity, live or kept.</param>
/// <param name="Member">The member it was.</param>
/// <param name="Column">The name of the column.</param>
/// <param name="Type">The GoodbQL type of the column; that of a reference is the type its target's key had.</param>
/// <param name="Default">The <c>@default</c> that stays on the column, or none.</param>
/// <param name="IsConcurrency">Whether it was a <c>@concurrency</c> member, whose column keeps a default of 0.</param>
/// <param name="Target">What a reference referred to; none for a member that held a value.</param>
/// <param name="Uniques">The names of the <c>unique</c> constraints over it alone, which stay.</param>
/// <param name="Since">The migration that kept it.</param>
internal sealed record KeptColumn(
    string Module,
    string Entity,
    string Member,
    string Column,
    string Type,
    MemberDefault? Default,
    bool IsConcurrency,
    KeptTarget? Target,
    EquatableArray<string> Uniques,
    string Since
)
{
    /// <summary>The part of the key that <see cref="Column"/> holds, of a reference to a key of several.</summary>
    public string Referenced { get; init; } = string.Empty;

    /// <summary>What names the part in <see cref="Column"/>, after the name of the reference.</summary>
    public string Suffix { get; init; } = string.Empty;

    /// <summary>The columns after the first, of a reference to a key of several.</summary>
    public EquatableArray<KeptPart> More { get; init; } = new([]);

    /// <summary>Every column that the member left, each with the part of the key that it holds.</summary>
    public IEnumerable<KeptPart> Parts =>
        More.Prepend(new KeptPart(Column, Referenced, Type, Suffix));
}

/// <summary>A column that a member left.</summary>
/// <param name="Column">The name of the column.</param>
/// <param name="Referenced">The part of the key that it holds; empty for a member of one column.</param>
/// <param name="Type">The GoodbQL type of the column.</param>
/// <param name="Suffix">What names the part in the column, after the name of the reference.</param>
internal sealed record KeptPart(string Column, string Referenced, string Type, string Suffix);

/// <summary>What a kept reference referred to.</summary>
/// <param name="Entity">
/// The entity as <c>module.Name</c>, under the name it has now; none once it was dropped.
/// </param>
/// <param name="Name">
/// The name of the entity without its module, which stays when it is dropped: a new one of that name is not it.
/// </param>
internal sealed record KeptTarget(string? Entity, string Name);

/// <summary>An entity that was kept: its table stays, with no foreign key.</summary>
/// <param name="Module">Its module.</param>
/// <param name="Entity">
/// What it was. Its references are columns now, those of <paramref name="References"/>, which alone say what they refer
/// to: the name of a target in the declaration may be in another module, or of an entity that was dropped.
/// </param>
/// <param name="References">A column for each of its references, in their order.</param>
/// <param name="Since">The migration that kept it.</param>
internal sealed record KeptEntity(
    string Module,
    EntityModel Entity,
    IReadOnlyList<KeptColumn> References,
    string Since
)
{
    /// <summary>As the <see cref="EntityIdentity.Id"/> it had while it was live.</summary>
    public int Id { get; init; }
}
