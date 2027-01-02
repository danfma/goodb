using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Sessions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Resolved key type and column bindings for a to-one reference as seen from a unit namespace (086).</summary>
internal sealed record ResolvedCatalogReferenceKey(
    CatalogEntity Target,
    string ClrKeyType,
    EntityKeyType KeyType,
    IReadOnlyList<ReferenceColumn> Columns,
    IReadOnlyList<BoundKeyPart> BoundParts
)
{
    public KeyIdentity Identity => new(Target, KeyType.Name);
}

/// <summary>
/// Which key a value is: two are compared with, and assigned to, each other where it is the same one (086). The name of the
/// type stands for its parts, as an entity has one type of each name.
/// </summary>
internal readonly record struct KeyIdentity(CatalogEntity Entity, string TypeName);

/// <summary>An entity as a unit sees it.</summary>
/// <param name="Model">The declaration.</param>
/// <param name="Module">The module that declares it.</param>
/// <param name="DefaultSchema">
/// The database schema of the module, which the <c>@table</c> of the entity may replace: <see cref="EntityTables"/> says
/// where the table is.
/// </param>
/// <param name="ClrName">
/// How the generated units name its type: in full when it is in another namespace than theirs, or when another module
/// uses the same name.
/// </param>
internal sealed record CatalogEntity(
    EntityModel Model,
    string Module,
    string DefaultSchema,
    string ClrName
)
{
    /// <summary>What a column that refers to an entity without a single key, or to none, is declared as.</summary>
    public const string KeyTypeWithoutKey = "Uuid";

    /// <summary>
    /// The member that is the key, or the first of the members that are; <see langword="null"/> without one.
    /// </summary>
    public PropertyModel? Key =>
        EntityColumns.SingleKey(Model) ?? Model.Properties.FirstOrDefault(x => x.IsPrimary);

    /// <summary>
    /// The type of the column that refers to this entity: the key's, or <c>Uuid</c> when no single member is the
    /// key, as the DDL declares it.
    /// </summary>
    public string KeyType => HasCompositeKey ? Model.Name : Key?.DslType ?? KeyTypeWithoutKey;

    /// <summary>
    /// Whether the key has several members, and so is a value of its own type, which is named by the entity.
    /// </summary>
    public bool HasCompositeKey => EntityColumns.HasCompositeKey(Model);

    /// <summary>The C# namespace of this entity, used to qualify companion key types (086).</summary>
    public string Namespace { get; init; } = string.Empty;

    /// <summary>Whether it is the row that several queries give (098), which is of no table and has no class.</summary>
    public bool IsOfQueries { get; init; }

    /// <summary>Whether generated units must qualify types from this entity's namespace.</summary>
    public bool NeedsQualification { get; init; }

    /// <summary>Qualifies a companion type declared in this entity's namespace as seen from the unit.</summary>
    public string Qualify(string typeName) =>
        NeedsQualification && Namespace.Length > 0 ? $"global::{Namespace}.{typeName}" : typeName;

    /// <summary>Whether a name is that of a member or of a reference of it.</summary>
    public bool HasMember(string name) =>
        Model.Properties.Any(x => x.Name == name) || Model.References.Any(x => x.Name == name);
}

/// <summary>
/// The entities of every module as the units of one namespace see them. A name means the entity of the module that uses
/// it; only when that module has none does it mean the one other entity of that name. An abstract entity has no table,
/// so no unit means it by a name. A reference to one is refused (ORM096); it is still resolved here, so that the units
/// of that file are read as written instead of as referring to a namesake.
/// </summary>
internal sealed class EntityCatalog(ProjectEntities project, string unitNamespace)
{
    private readonly Dictionary<ProjectEntity, CatalogEntity> _seen = new(
        ReferenceIdentity<ProjectEntity>.Instance
    );

    private readonly Dictionary<CatalogEntity, (EntityKey Key, bool ReachedLacking)> _keys = new(
        ReferenceIdentity<CatalogEntity>.Instance
    );

    private NamingConvention? _keysConvention;

    /// <summary>
    /// How many times what was asked for was an entity that lacks members for a broken alias or a refused trait, or a
    /// session value of a scalar with two bases (131): what would be found wrong with a unit that reaches one follows
    /// from that (035).
    /// </summary>
    public int LackingEntitiesReached { get; private set; }

    /// <summary>
    /// How many times a unit named a reference that the schema refuses: what would be found wrong with the unit may
    /// follow from that.
    /// </summary>
    public int RefusedReferencesNamed { get; private set; }

    /// <summary>
    /// How many times what was asked for was an entity or a record that is not generated, for an error of its file
    /// (#240) or for its name (#251), so that no unit that reaches it is either.
    /// </summary>
    public int WithheldTypesReached { get; private set; }

    /// <summary>The databases that the project says its schema runs on (077).</summary>
    public TargetDatabase Database => project.Settings.Database;

    /// <summary>The naming convention of the project.</summary>
    public NamingConvention Naming => project.Settings.Naming;

    /// <summary>The functions of every module (042).</summary>
    public ProjectFunctions Functions => project.Functions;

    /// <summary>Where the <c>@default</c> of a member left out finds its function.</summary>
    public FunctionLookup DefaultFunctions => project.DefaultFunctions;

    /// <summary>Whether no statement planned here has a session (031).</summary>
    public bool HasNoSession => project.HasNoSession;

    /// <summary>Whether <paramref name="row"/> has a member of the name, computed ones too (106).</summary>
    public bool HasMemberOrComputed(CatalogEntity row, string name) =>
        row.Model.Properties.Any(x => x.Name == name)
        || row.Model.References.Any(x => x.Name == name)
        || Functions.Written.RowMembers.Find(row, name) is not null;

    /// <summary>
    /// The entity, the template or the view that an extension (106) of <paramref name="module"/> names, if any.
    /// </summary>
    public CatalogEntity? Extended(string name, string module) =>
        project.Extended(name, module)?.SeenFrom(unitNamespace);

    /// <summary>The entity <paramref name="name"/> means in <paramref name="module"/>, if it means exactly one.</summary>
    public CatalogEntity? Find(string name, string module)
    {
        if (project.Meant(name, module) is not { } declared)
        {
            return null;
        }

        if (declared.Model.LacksMembers)
        {
            LackingEntitiesReached++;
        }

        return Seen(declared);
    }

    /// <summary>The C# record of the <c>record</c> that a module means by a name, or null (048).</summary>
    public string? ItemRecord(string name, string module) => Record(name, module)?.ClrName;

    public ProjectRecord? Record(string name, string module)
    {
        var record = project.Record(module, name);

        if (record is { IsWithheld: true })
        {
            WithheldTypesReached++;
        }

        return record;
    }

    /// <summary>
    /// Tells of a C# type that a result builds, which is one of the user or the record of a <c>record</c>, so that it
    /// counts among <see cref="WithheldTypesReached"/>.
    /// </summary>
    public void ReachType(string typeName)
    {
        if (project.WithholdsRecord(typeName))
        {
            WithheldTypesReached++;
        }
    }

    /// <summary>Whether the table that holds the member may lack the constraints that the member declares (049).</summary>
    public bool IsOfAnExternalEntity(PropertyModel member) => project.IsOfAnExternalEntity(member);

    /// <summary>The modules that declare a session value of that name (123).</summary>
    public IEnumerable<string> ModulesWithSession(string name) => project.ModulesWithSession(name);

    /// <param name="name">The value, with the module that declares it.</param>
    public SessionValueAccess? SessionValue(SessionName name)
    {
        var access = project.SessionValue(name);

        if (access is { Declared.IsDisputed: true })
        {
            LackingEntitiesReached++;
        }

        return access;
    }

    /// <summary>The members of <paramref name="entity"/> that a list keeps the position of its elements in.</summary>
    public IReadOnlyList<ListPosition> PositionsOf(CatalogEntity entity) =>
        project.PositionsOf(entity.Module, entity.Model.Name);

    /// <summary>
    /// The entity a reference of <paramref name="owner"/> points to, for a unit that names the reference.
    /// </summary>
    public CatalogEntity? Target(CatalogEntity owner, ReferenceModel reference)
    {
        var target = Referred(owner, reference);

        // That an entity without a key cannot be reached is said of the unit too (ORM098).
        if (
            reference.IsRefused
            && (target is null || EntityColumns.KeyNames(target.Model).Count > 0)
        )
        {
            RefusedReferencesNamed++;
        }

        return target;
    }

    // The order of ProjectEntities.Referred, which cannot be asked here: only an entity found by its name counts among
    // those that lack members. A refused reference is not counted, as the columns of a whole entity are read here too.
    private CatalogEntity? Referred(CatalogEntity owner, ReferenceModel reference)
    {
        if (reference.CollectionTable is { } table)
        {
            return new CatalogEntity(table, owner.Module, owner.DefaultSchema, string.Empty);
        }

        // The module that the reference was linked to; the owner's where nothing linked it.
        var module = reference.TargetModule ?? owner.Module;

        return
            (
                project.Template(module, reference.TargetEntity)
                ?? project.Repeated(module, reference.TargetEntity)
            )
                is { } declared
            ? Seen(declared)
            : Find(reference.TargetEntity, module);
    }

    /// <summary>
    /// The type of the column of a reference. A reference to an entity that is not there has one too: the schema says what is
    /// wrong with it, and a unit that only reads the column has nothing to add.
    /// </summary>
    public string KeyTypeOf(CatalogEntity owner, ReferenceModel reference) =>
        Referred(owner, reference)?.KeyType ?? CatalogEntity.KeyTypeWithoutKey;

    /// <summary>Resolves the C# key type and columns for a to-one reference of <paramref name="owner"/> (086).</summary>
    public ResolvedCatalogReferenceKey? ReferenceKeyOf(
        CatalogEntity owner,
        ReferenceModel reference,
        NamingConvention convention
    )
    {
        if (Target(owner, reference) is not { } target)
        {
            return null;
        }

        if (
            ReferenceKeyTypes.ForReference(owner.Model, reference, project.Targets, convention)
            is not { } resolved
        )
        {
            return null;
        }

        var clrKeyType = target.Qualify(resolved.KeyType.Name);

        return new ResolvedCatalogReferenceKey(
            target,
            clrKeyType,
            resolved.KeyType,
            resolved.Columns,
            resolved.BoundParts
        );
    }

    /// <summary>
    /// Resolves the C# key type for an entity parameter or record member (with optional <c>by (…)</c> parts) (086).
    /// </summary>
    public EntityKeyType? KeyTypeOf(
        CatalogEntity target,
        EquatableArray<ReferenceByPart> keyParts,
        NamingConvention convention,
        out string? error
    ) =>
        ReferenceKeyTypes.ForKeyParts(
            target.Model,
            keyParts,
            project.Targets,
            convention,
            out error
        );

    /// <summary>
    /// What the column is in the primary key of the table of <paramref name="entity"/>. It is asked of the column, which
    /// more than one member may hold (040).
    /// </summary>
    public KeyStanding KeyStandingOf(
        CatalogEntity entity,
        string column,
        NamingConvention convention
    )
    {
        var key = KeyOf(entity, convention).Columns;

        if (key.All(x => x.Column != column))
        {
            return KeyStanding.None;
        }

        return key.Count == 1 ? KeyStanding.Whole : KeyStanding.Part;
    }

    /// <summary>The column that holds a member of a row of <paramref name="entity"/>, read under an alias.</summary>
    public ColumnExpr ColumnOf(
        CatalogEntity entity,
        PropertyModel member,
        string? alias,
        NamingConvention convention
    ) =>
        ColumnOf(
            entity,
            EntityColumns.ValueColumn(member, convention),
            member.Stored,
            alias,
            convention
        );

    /// <summary>A column of the table of <paramref name="entity"/>, read under an alias.</summary>
    public ColumnExpr ColumnOf(
        CatalogEntity entity,
        string column,
        StoredType stored,
        string? alias,
        NamingConvention convention
    ) => new(alias, column, stored) { Key = KeyStandingOf(entity, column, convention) };

    /// <summary>
    /// The columns of a to-one reference of <paramref name="owner"/>, each with what it holds. One that the schema
    /// refuses has one column that no member has, so that a unit that does not name it is still held to the rules.
    /// </summary>
    public IReadOnlyList<ReferenceColumn> ColumnsOf(
        CatalogEntity owner,
        ReferenceModel reference,
        NamingConvention convention
    ) =>
        reference.IsRefused
            ?
            [
                .. ColumnsOf(owner, reference, target: null, convention)
                    .Select(x =>
                        x with
                        {
                            Column = $"{x.Column} (refused)",
                            Names = new EquatableArray<string>([reference.Name, "refused"]),
                        }
                    ),
            ]
            : ColumnsOf(owner, reference, Referred(owner, reference), convention);

    private IReadOnlyList<ReferenceColumn> ColumnsOf(
        CatalogEntity owner,
        ReferenceModel reference,
        CatalogEntity? target,
        NamingConvention convention
    ) => KeyColumns.OfReference(owner, reference, target, x => x.Model, Referred, convention);

    /// <summary>The columns of the primary key of an entity, or why none can be held.</summary>
    public EntityKey KeyOf(CatalogEntity entity, NamingConvention convention)
    {
        if (_keysConvention != convention)
        {
            _keys.Clear();
            _keysConvention = convention;
        }

        if (_keys.TryGetValue(entity, out var cached))
        {
            if (cached.ReachedLacking)
            {
                LackingEntitiesReached++;
            }

            return cached.Key;
        }

        var before = LackingEntitiesReached;
        var key = KeyColumns.Of(entity, x => x.Model, Referred, convention);

        _keys[entity] = (key, LackingEntitiesReached > before);

        return key;
    }

    /// <summary>
    /// Whether several modules declare an entity of the name: of one that <see cref="Find"/> found nothing for, that is
    /// why.
    /// </summary>
    public bool IsAmbiguous(string name) => project.Named(name) is { Count: > 1 };

    /// <summary>Reports why <see cref="Find"/> found nothing for a unit (ORM010 or ORM043).</summary>
    public DiagnosticInfo Unresolved(string unitName, string name, LocationInfo location)
    {
        var byModule = project.Named(name);

        if (byModule is null && project.IsTrait(name))
        {
            return new DiagnosticInfo(
                DiagnosticDescriptors.TraitAsType,
                location,
                new EquatableArray<string>([$"Unit '{unitName}' cannot use", name])
            );
        }

        return byModule is not null
            ? new DiagnosticInfo(
                DiagnosticDescriptors.AmbiguousEntity,
                location,
                new EquatableArray<string>([
                    unitName,
                    name,
                    string.Join(", ", byModule.Keys),
                    QualifiedTypeName.Join(byModule.Keys.First(), name),
                ])
            )
            : new DiagnosticInfo(
                DiagnosticDescriptors.UnknownQueryEntity,
                location,
                new EquatableArray<string>([unitName, name])
            );
    }

    private CatalogEntity Seen(ProjectEntity declared)
    {
        if (declared.IsWithheld)
        {
            WithheldTypesReached++;
        }

        if (!_seen.TryGetValue(declared, out var seen))
        {
            seen = declared.SeenFrom(unitNamespace);
            _seen[declared] = seen;
        }

        return seen;
    }
}
