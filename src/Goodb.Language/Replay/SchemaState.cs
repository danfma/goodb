using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Functions;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Replay;

/// <summary>
/// The schema that the migrations give (specs/031), at one point of them. The <c>SchemaOverride</c> of an entity is the
/// one of its own <c>@table</c>: that of its module is <c>ModuleSchema</c>.
/// </summary>
/// <param name="Modules">What is live, in the order created. Nothing kept is in it, and nothing kept has a foreign key.</param>
/// <param name="Columns">The members that left an entity and keep their column, the entity kept or not.</param>
/// <param name="Entities">The kept entities. Their module may be kept or live.</param>
/// <param name="KeptModules">The kept modules.</param>
/// <param name="Identities">
/// What tells each live entity from another of the same name: the same through every rename and move, so that two states
/// can be compared.
/// </param>
internal sealed record SchemaState(
    IReadOnlyList<SchemaModel> Modules,
    IReadOnlyList<KeptColumn> Columns,
    IReadOnlyList<KeptEntity> Entities,
    IReadOnlyList<KeptModule> KeptModules,
    IReadOnlyList<EntityIdentity> Identities
)
{
    public static SchemaState Empty { get; } = new([], [], [], [], []);

    /// <summary>
    /// Which entity each reference of a live entity means at this state. Between two moves the name that a reference is
    /// written with does not say it: another entity may have it where the owner is. A reference that waits for an entity
    /// of its name to show up is not among them.
    /// </summary>
    public IReadOnlyList<ReferenceTarget> Targets { get; init; } = [];

    /// <summary>The extensions of the database (043), live and kept, in the order of their names.</summary>
    public IReadOnlyList<ReplayedExtension> Extensions { get; init; } = [];

    /// <summary>
    /// The databases that the migrations were replayed for (077), which say what a check can be in the middle of a file.
    /// </summary>
    public TargetDatabase Database { get; init; } = TargetDatabase.Every;

    /// <summary>The session values that an entity of the module may read (123), those of kept modules included.</summary>
    public IReadOnlyList<SessionValueModel> SessionsSeenBy(string module) =>
        SeenSessions.From(
            module,
            Modules
                .Select(x => (x.ModuleName, x.Sessions.AsEnumerable()))
                .Concat(KeptModules.Select(x => (x.Name, x.Sessions.AsEnumerable())))
        );

    /// <summary>The function that a module, live or kept, has by that name at this state, if any.</summary>
    public DatabaseFunction? Function(string module, string name) =>
        (
            Modules.FirstOrDefault(x => x.ModuleName == module)?.ModuleFunctions
            ?? KeptModules.FirstOrDefault(x => x.Name == module)?.Functions
        )?.FirstOrDefault(x => x.Name == name);
}

/// <summary>An extension of PostgreSQL that the migrations activated.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Schema">The database schema of its objects.</param>
/// <param name="KeptSince">The migration that kept it, or null while it is live.</param>
internal sealed record ReplayedExtension(string Name, string Schema, string? KeptSince = null);

/// <summary>What a reference of a live entity means.</summary>
/// <param name="Owner">The entity of the reference.</param>
/// <param name="Member">The reference.</param>
/// <param name="Target">The entity it means, live or kept, by the name it has at that state.</param>
internal sealed record ReferenceTarget(
    QualifiedEntityName Owner,
    string Member,
    QualifiedEntityName Target
);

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

    /// <summary>Its functions of the database (066), which the defaults of its kept tables go on calling.</summary>
    public EquatableArray<DatabaseFunction> Functions { get; init; } = new([]);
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
    /// <summary>It as a member: nullable, with the default that it keeps.</summary>
    public PropertyModel AsMember() =>
        new(Member, Type, Type, IsNullable: true, IsPrimary: false, IsConcurrency)
        {
            Default = Default,
        };

    /// <summary>The part of the key that <see cref="Column"/> holds, of a reference to a key of several.</summary>
    public string Referenced { get; init; } = string.Empty;

    /// <summary>The type of <see cref="Column"/> in PostgreSQL, when it is not that of <see cref="Type"/> (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The size that the type of the member said of the column (079); null for none.</summary>
    public TypeSize? Size { get; init; }

    /// <summary>What names the part in <see cref="Column"/>, after the name of the reference.</summary>
    public string Suffix { get; init; } = string.Empty;

    /// <summary>As <see cref="KeptPart.Path"/>, of the part in <see cref="Column"/>.</summary>
    public EquatableArray<KeyMember> Path { get; init; } = new([]);

    /// <summary>As <see cref="KeptPart.Renamed"/>, of the part in <see cref="Column"/>.</summary>
    public KeyPartName? Renamed { get; init; }

    /// <summary>As <see cref="KeptPart.HasLeftTheKey"/>, of the part in <see cref="Column"/>.</summary>
    public bool HasLeftTheKey { get; init; }

    /// <summary>The columns after the first, of a reference to a key of several.</summary>
    public EquatableArray<KeptPart> More { get; init; } = new([]);

    /// <summary>
    /// The columns that the reference had when it was kept, in the order of the key, those that its owner holds among
    /// them. A kept entity changes no member, so that they are its columns until it is restored or dropped.
    /// </summary>
    public IReadOnlyList<ReferenceColumn> Held { get; init; } = [];

    /// <summary>Every column that the member left, each with the part of the key that it holds.</summary>
    public IEnumerable<KeptPart> Parts =>
        More.Prepend(
            new KeptPart(Column, Referenced, Type, Suffix)
            {
                ColumnType = ColumnType,
                Path = Path,
                Renamed = Renamed,
                HasLeftTheKey = HasLeftTheKey,
            }
        );

    /// <summary>Whether it holds parts of a key of several, those that its owner shares with it left out.</summary>
    public bool IsOfAKey => Referenced.Length > 0;

    /// <summary>
    /// Whether a part is not in the key as it was when it was kept. The names of the columns alone say which part each
    /// holds, so that they may be those of other parts now.
    /// </summary>
    public bool HasOtherParts => Parts.Any(x => x.HasLeftTheKey || x.Renamed is not null);

    /// <summary>The same columns, with what is known of each part changed.</summary>
    public KeptColumn With(System.Func<KeptPart, KeptPart> change)
    {
        var parts = Parts.Select(change).ToList();

        return this with
        {
            Path = parts[0].Path,
            Renamed = parts[0].Renamed,
            HasLeftTheKey = parts[0].HasLeftTheKey,
            More = new EquatableArray<KeptPart>([.. parts.Skip(1)]),
        };
    }
}

/// <summary>A column that a member left.</summary>
/// <param name="Column">The name of the column.</param>
/// <param name="Referenced">The part of the key that it holds; empty for a member of one column.</param>
/// <param name="Type">The GoodbQL type of the column.</param>
/// <param name="Suffix">What names the part in the column, after the name of the reference.</param>
internal sealed record KeptPart(string Column, string Referenced, string Type, string Suffix)
{
    /// <summary>The type of the column in PostgreSQL, when it is not that of <see cref="Type"/> (044).</summary>
    public DatabaseColumnType? ColumnType { get; init; }

    /// <summary>The members that the part is read through, from the target on, under the names they have now.</summary>
    public EquatableArray<KeyMember> Path { get; init; } = new([]);

    /// <summary>What the part of the key is called now, when it is not what it was called when it was kept.</summary>
    public KeyPartName? Renamed { get; init; }

    /// <summary>Whether the key has the part no more, though another one may have its name.</summary>
    public bool HasLeftTheKey { get; init; }

    public KeyPartName NameWhenKept => new(Referenced, Suffix);

    public KeptPart WithMember(KeyMember from, string to) =>
        this with
        {
            Path = new EquatableArray<KeyMember>([
                .. Path.Select(x => x == from ? x with { Member = to } : x),
            ]),
        };

    /// <summary>With the name that the key gives it, or that it had last when the key has it no more.</summary>
    public KeptPart Named(IReadOnlyDictionary<EquatableArray<KeyMember>, KeyPartName> names) =>
        names.TryGetValue(Path, out var name)
            ? this with
            {
                Renamed = name == NameWhenKept ? null : name,
                HasLeftTheKey = false,
            }
            : this with
            {
                HasLeftTheKey = true,
            };
}

/// <summary>A reference of a kept entity that shares every part of its key, which keeps no column.</summary>
/// <param name="Target">What it referred to.</param>
/// <param name="Columns">The columns that it held it by, all of them of other members.</param>
internal sealed record SharedReferenceKept(
    KeptTarget Target,
    IReadOnlyList<ReferenceColumn> Columns
);

/// <summary>What a kept reference referred to.</summary>
/// <param name="Entity">
/// The entity as <c>module.Name</c>, under the name it has now; none once it was dropped.
/// </param>
/// <param name="Name">
/// The name of the entity without its module, which stays when it is dropped: a new one of that name is not it.
/// </param>
internal sealed record KeptTarget(string? Entity, string Name)
{
    /// <summary>
    /// Whether that name is the one it is of. Of one that was dropped only the name without the module is left, which any
    /// entity of that name has.
    /// </summary>
    public bool HasNameOf(QualifiedEntityName entity) =>
        Entity is null ? Name == entity.Entity : Entity == entity.ToString();
}

/// <summary>An entity that was kept: its table stays, with no foreign key.</summary>
/// <param name="Module">Its module.</param>
/// <param name="Entity">
/// What it was. Its references are columns now, those of <paramref name="References"/>, which alone say what they refer
/// to: the name of a target in the declaration may be in another module, or of an entity that was dropped.
/// </param>
/// <param name="References">A column for each of its references, in their order.</param>
/// <param name="Since">The migration that kept it.</param>
/// <param name="Id">As the <see cref="EntityIdentity.Id"/> it had while it was live.</param>
internal sealed record KeptEntity(
    string Module,
    EntityModel Entity,
    IReadOnlyList<KeptColumn> References,
    string Since,
    int Id
)
{
    /// <summary>The references that share every part, for which <see cref="References"/> has no column.</summary>
    public required IReadOnlyDictionary<string, SharedReferenceKept> Shared { get; init; }
}
