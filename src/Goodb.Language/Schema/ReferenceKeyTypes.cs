using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// One generated key value type for an entity: either its primary key (<c>&lt;Entity&gt;Key</c>) or an alternate
/// unconditional unique key (<c>&lt;Entity&gt;By&lt;Parts&gt;</c>) (086).
/// </summary>
/// <param name="Name">The C# type name, e.g. <c>StudentKey</c> or <c>RoomByTenantIdAndCode</c>.</param>
/// <param name="IsPrimary">Whether this is the entity's primary key type (<c>&lt;Entity&gt;Key</c>).</param>
/// <param name="Parts">The scalar properties of the key type, in declared constraint column order.</param>
/// <param name="UniqueMembers">The GoodbQL member names of the primary key or <c>unique</c> constraint.</param>
internal sealed record EntityKeyType(
    string Name,
    bool IsPrimary,
    IReadOnlyList<KeyProperty> Parts,
    IReadOnlyList<string> UniqueMembers
);

/// <summary>One candidate alternate key type together with the source location of its <c>unique</c> declaration.</summary>
internal sealed record DeclaredAlternateKey(EntityKeyType KeyType, LocationInfo? Location);

/// <summary>One scalar part of a resolved key paired with the owner column that holds it (086).</summary>
internal readonly record struct BoundKeyPart(KeyProperty Part, ReferenceColumn Column);

/// <summary>Resolved key type and column bindings for a to-one reference (086).</summary>
internal sealed record ReferenceKeyResolution(
    EntityModel Target,
    EntityKeyType KeyType,
    IReadOnlyList<ReferenceColumn> Columns,
    IReadOnlyList<BoundKeyPart> BoundParts
);

/// <summary>
/// Single source of truth for generated key value types (<c>&lt;Entity&gt;Key</c> and
/// <c>&lt;Entity&gt;By&lt;Parts&gt;</c>) and mapping references to them (086).
/// </summary>
internal static class ReferenceKeyTypes
{
    /// <summary>Returns the generated <c>{Module}KeyExtensions</c> class name for <paramref name="moduleName"/>.</summary>
    public static string KeyExtensionsTypeName(string moduleName) =>
        string.Concat(
            moduleName
                .Split(['.'], StringSplitOptions.RemoveEmptyEntries)
                .Select(Naming.ToPascalCase)
        ) + "KeyExtensions";

    /// <summary>Returns the scalar parts of <paramref name="keyType"/> that share the enclosing key struct's name.</summary>
    public static IEnumerable<KeyProperty> SelfNamedParts(EntityKeyType keyType) =>
        keyType.Parts.Where(x => x.Name == keyType.Name);

    /// <summary>Returns whether any scalar part of <paramref name="keyType"/> shares the enclosing key struct's name.</summary>
    public static bool HasSelfNamedPart(EntityKeyType keyType) => SelfNamedParts(keyType).Any();

    /// <summary>Returns whether two or more scalar parts of <paramref name="keyType"/> share the same C# name.</summary>
    public static bool HasDuplicatePartNames(EntityKeyType keyType) =>
        keyType.Parts.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count()
        < keyType.Parts.Count;

    /// <summary>
    /// Computes the alternate key type name for <paramref name="entityName"/> over <paramref name="members"/>
    /// (PascalCase parts joined with <c>And</c>, in target constraint order).
    /// </summary>
    public static string AlternateKeyTypeName(string entityName, IReadOnlyList<string> members) =>
        entityName + "By" + string.Join("And", members.Select(UniqueMemberPascalCase));

    /// <summary>The primary key type (<c>&lt;Entity&gt;Key</c>) of <paramref name="entity"/>, or null without a PK.</summary>
    public static EntityKeyType? PrimaryKeyOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var parts = EntityKeyProperties.Of(entity, targets, convention);

        return parts.Count == 0
            ? null
            : new EntityKeyType(
                EntityKeyProperties.TypeName(entity.Name),
                IsPrimary: true,
                parts,
                EntityColumns.KeyNames(entity)
            );
    }

    /// <summary>
    /// Every alternate unique key type (<c>&lt;Entity&gt;By&lt;Parts&gt;</c>) emitted for <paramref name="entity"/>,
    /// skipping any <c>unique</c> whose parts are not all key-usable, that holds the whole primary key (which uses
    /// <c>&lt;Entity&gt;Key</c>), or that duplicates an earlier constraint's column set or generated name.
    /// </summary>
    public static IReadOnlyList<EntityKeyType> AlternateKeysOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<EntityKeyType>();

        foreach (var candidate in DeclaredAlternateKeysOf(entity, targets, convention))
        {
            if (seenNames.Add(candidate.KeyType.Name))
            {
                result.Add(candidate.KeyType);
            }
        }

        return result;
    }

    /// <summary>
    /// All valid alternate key candidates on <paramref name="entity"/> (deduplicated by column set, preserving
    /// distinct column sets with colliding names so <c>ORM632</c> can report them).
    /// </summary>
    public static IReadOnlyList<DeclaredAlternateKey> DeclaredAlternateKeysOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var resolution = new KeyResolution<EntityModel>(
            x => x,
            (_, reference) => targets.Target(reference),
            convention
        );

        var primaryKey = resolution.KeyOf(entity);

        var primaryColumns =
            primaryKey.Problem == KeyProblem.None && primaryKey.Columns.Count > 0
                ? new HashSet<string>(
                    primaryKey.Columns.Select(x => x.Column),
                    StringComparer.Ordinal
                )
                : new HashSet<string>(StringComparer.Ordinal);

        var seenColumnSets = new List<HashSet<string>>();
        var result = new List<DeclaredAlternateKey>();

        foreach (var (members, location) in DeclaredUniques(entity))
        {
            if (
                EvaluateAlternateKey(
                    entity,
                    members,
                    location,
                    resolution,
                    targets,
                    primaryColumns,
                    seenColumnSets
                ) is
                { } alternate
            )
            {
                result.Add(alternate);
            }
        }

        return result;
    }

    /// <summary>Primary key (when present) followed by all emitted alternate keys of <paramref name="entity"/>.</summary>
    public static IReadOnlyList<EntityKeyType> AllKeysOf(
        EntityModel entity,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var keys = new List<EntityKeyType>();

        if (PrimaryKeyOf(entity, targets, convention) is { } primary)
        {
            keys.Add(primary);
        }

        keys.AddRange(AlternateKeysOf(entity, targets, convention));

        return keys;
    }

    /// <summary>Resolves the C# key type and columns for a to-one <paramref name="reference"/> on <paramref name="owner"/>.</summary>
    public static ReferenceKeyResolution? ForReference(
        EntityModel owner,
        ReferenceModel reference,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        if (targets.Target(reference) is not { } target)
        {
            return null;
        }

        var columns = targets.ColumnsOf(owner, reference, convention);

        if (columns.Count == 0)
        {
            return null;
        }

        var referencedColumns = new HashSet<string>(
            columns.Select(x => x.Referenced),
            StringComparer.Ordinal
        );

        var primary = PrimaryKeyOf(target, targets, convention);

        if (primary is not null && primary.Parts.All(x => referencedColumns.Contains(x.Column)))
        {
            return new ReferenceKeyResolution(
                target,
                primary,
                columns,
                PairParts(primary, columns)
            );
        }

        var matched = MatchAlternateKey(
            target,
            reference.KeyParts.Select(x => x.Part),
            referencedColumns,
            targets,
            convention
        );

        return matched is not null
            ? new ReferenceKeyResolution(target, matched, columns, PairParts(matched, columns))
            : null;
    }

    /// <summary>
    /// Resolves the C# key type for an explicit (or omitted) <c>by (…)</c> key clause on a unit parameter or record
    /// member pointing at <paramref name="target"/> (086). Reports a human-readable reason in <paramref name="error"/>
    /// when the clause is invalid.
    /// </summary>
    public static EntityKeyType? ForKeyParts(
        EntityModel target,
        EquatableArray<ReferenceByPart> keyParts,
        ReferenceTargets targets,
        NamingConvention convention,
        out string? error
    )
    {
        error = null;
        var primary = PrimaryKeyOf(target, targets, convention);

        if (keyParts.Count == 0)
        {
            return ResolveOmittedKeyParts(target, primary, targets, convention, out error);
        }

        if (!TryCollectWrittenMembers(keyParts, out var members, out error))
        {
            return null;
        }

        var resolution = new KeyResolution<EntityModel>(
            x => x,
            (_, reference) => targets.Target(reference),
            convention
        );

        if (FindUnusableKeyMember(target, members, resolution, targets) is { } unusable)
        {
            error = $"'{unusable}' is not a key-usable member of '{target.Name}'";

            return null;
        }

        var referencedColumns = ResolveMemberColumnSet(target, members, resolution, out error);

        if (referencedColumns is null)
        {
            return null;
        }

        return MatchTargetKey(
            target,
            members,
            referencedColumns,
            primary,
            resolution,
            targets,
            convention,
            out error
        );
    }

    private static EntityKeyType? ResolveOmittedKeyParts(
        EntityModel target,
        EntityKeyType? primary,
        ReferenceTargets targets,
        NamingConvention convention,
        out string? error
    )
    {
        error = null;

        if (primary is not null)
        {
            return primary;
        }

        var alternates = AlternateKeysOf(target, targets, convention);

        var suggestion =
            alternates.Count > 0
                ? $"; write 'by ({string.Join(", ", alternates[0].UniqueMembers)})' to pass an alternate key"
                : string.Empty;

        error = $"'{target.Name}' has no primary key{suggestion}";

        return null;
    }

    private static bool TryCollectWrittenMembers(
        EquatableArray<ReferenceByPart> keyParts,
        out List<string> members,
        out string? error
    )
    {
        error = null;
        members = new List<string>(keyParts.Count);

        if (keyParts.Any(x => x.IsShared))
        {
            error =
                "'shared' is only valid on entity references, not on parameters or records; list the target key parts alone";

            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var part in keyParts)
        {
            if (!seen.Add(part.Part))
            {
                error = $"'{part.Part}' is listed more than once in 'by (…)'";

                return false;
            }

            members.Add(part.Part);
        }

        return true;
    }

    private static string? FindUnusableKeyMember(
        EntityModel target,
        IReadOnlyList<string> members,
        KeyResolution<EntityModel> resolution,
        ReferenceTargets targets
    ) => members.FirstOrDefault(m => !AllPartsKeyUsable(target, [m], resolution, targets));

    private static HashSet<string>? ResolveMemberColumnSet(
        EntityModel target,
        IReadOnlyList<string> members,
        KeyResolution<EntityModel> resolution,
        out string? error
    )
    {
        error = null;
        var resolvedKey = resolution.KeyOfMembers(target, members);

        if (resolvedKey.Problem != KeyProblem.None || resolvedKey.Columns.Count == 0)
        {
            error =
                $"'{string.Join(", ", members)}' could not be resolved as a key of '{target.Name}'";

            return null;
        }

        if (resolvedKey.Columns.Count > KeyColumns.MaxColumns)
        {
            error = $"key exceeds the maximum of {KeyColumns.MaxColumns} columns";

            return null;
        }

        return new HashSet<string>(
            resolvedKey.Columns.Select(x => x.Column),
            StringComparer.Ordinal
        );
    }

    private static EntityKeyType? MatchTargetKey(
        EntityModel target,
        IReadOnlyList<string> members,
        HashSet<string> referencedColumns,
        EntityKeyType? primary,
        KeyResolution<EntityModel> resolution,
        ReferenceTargets targets,
        NamingConvention convention,
        out string? error
    )
    {
        error = null;

        if (primary is not null && referencedColumns.SetEquals(primary.Parts.Select(x => x.Column)))
        {
            return primary;
        }

        var hasMatchingUnique = DeclaredUniques(target)
            .Any(u =>
            {
                var key = resolution.KeyOfMembers(target, u.Members);

                return key.Problem == KeyProblem.None
                    && key.Columns.Count > 0
                    && referencedColumns.SetEquals(key.Columns.Select(c => c.Column));
            });

        if (!hasMatchingUnique)
        {
            error = MissingUniqueError(target.Name, members);

            return null;
        }

        if (primary is not null && primary.Parts.All(x => referencedColumns.Contains(x.Column)))
        {
            return primary;
        }

        var matchedAlternate = MatchAlternateKey(
            target,
            members,
            referencedColumns,
            targets,
            convention
        );

        if (matchedAlternate is null)
        {
            error = MissingUniqueError(target.Name, members);

            return null;
        }

        return matchedAlternate;
    }

    private static EntityKeyType? MatchAlternateKey(
        EntityModel target,
        IEnumerable<string> writtenPartNames,
        HashSet<string> referencedColumns,
        ReferenceTargets targets,
        NamingConvention convention
    )
    {
        var writtenParts = new HashSet<string>(writtenPartNames, StringComparer.Ordinal);
        var alternates = AlternateKeysOf(target, targets, convention);

        return alternates.FirstOrDefault(x =>
                writtenParts.SetEquals(x.UniqueMembers)
                && referencedColumns.SetEquals(x.Parts.Select(p => p.Column))
            )
            ?? alternates.FirstOrDefault(x =>
                referencedColumns.SetEquals(x.Parts.Select(p => p.Column))
            );
    }

    private static string MissingUniqueError(string entityName, IReadOnlyList<string> members) =>
        $"'{entityName}' has no primary key or unconditional unique constraint over ({string.Join(", ", members)})";

    private static List<BoundKeyPart> PairParts(
        EntityKeyType keyType,
        IReadOnlyList<ReferenceColumn> columns
    )
    {
        var bound = new List<BoundKeyPart>(keyType.Parts.Count);

        foreach (var part in keyType.Parts)
        {
            if (columns.FirstOrDefault(x => x.Referenced == part.Column) is { } matched)
            {
                bound.Add(new BoundKeyPart(part, matched));
            }
        }

        return bound;
    }

    /// <summary>
    /// Formats <paramref name="keyTypeName"/> for emission inside <paramref name="currentNamespace"/>: bare when in the
    /// same namespace, <c>global::&lt;ns&gt;.&lt;name&gt;</c> when referencing another namespace.
    /// </summary>
    public static string QualifiedTypeName(
        EntityModel? target,
        string keyTypeName,
        string currentNamespace,
        ProjectSettings settings,
        string currentModule
    )
    {
        if (target?.DeclaredIn is not { } file)
        {
            return keyTypeName;
        }

        var targetNamespace = settings.NamespaceOf(file, target.Module ?? currentModule);

        return targetNamespace == currentNamespace
            ? keyTypeName
            : $"global::{targetNamespace}.{keyTypeName}";
    }

    private static DeclaredAlternateKey? EvaluateAlternateKey(
        EntityModel entity,
        IReadOnlyList<string> members,
        LocationInfo? location,
        KeyResolution<EntityModel> resolution,
        ReferenceTargets targets,
        HashSet<string> primaryColumns,
        List<HashSet<string>> seenColumnSets
    )
    {
        if (!AllPartsKeyUsable(entity, members, resolution, targets))
        {
            return null;
        }

        var key = resolution.KeyOfMembers(entity, members);

        if (
            key.Problem != KeyProblem.None
            || key.Columns.Count == 0
            || key.Columns.Count > KeyColumns.MaxColumns
        )
        {
            return null;
        }

        var columnSet = new HashSet<string>(
            key.Columns.Select(x => x.Column),
            StringComparer.Ordinal
        );

        // When a unique holds the whole primary key, <Entity>Key is its type (086).
        if (primaryColumns.Count > 0 && primaryColumns.IsSubsetOf(columnSet))
        {
            return null;
        }

        if (seenColumnSets.Any(x => x.SetEquals(columnSet)))
        {
            return null;
        }

        seenColumnSets.Add(columnSet);

        var parts = EntityKeyProperties.Of(entity, key);

        return new DeclaredAlternateKey(
            new EntityKeyType(
                AlternateKeyTypeName(entity.Name, members),
                IsPrimary: false,
                parts,
                members
            ),
            location
        );
    }

    private static string UniqueMemberPascalCase(string member) =>
        string.Concat(member.Split('.').Select(Naming.ToPascalCase));

    private static IEnumerable<(
        IReadOnlyList<string> Members,
        LocationInfo? Location
    )> DeclaredUniques(EntityModel entity) =>
        entity
            .Properties.Where(x => x.Constraints.Any(c => c.Kind == ConstraintKind.Unique))
            .Select(x =>
                (
                    Members: (IReadOnlyList<string>)[x.Name],
                    Location: (LocationInfo?)(
                        x.Constraints.First(c => c.Kind == ConstraintKind.Unique).Location
                        ?? x.NameLocation
                    )
                )
            )
            .Concat(
                entity
                    .Constraints.Where(x => x.Kind == ConstraintKind.Unique && x.Targets.Count > 0)
                    .Select(x =>
                        (
                            Members: (IReadOnlyList<string>)[.. x.Targets],
                            Location: (LocationInfo?)x.Location
                        )
                    )
            );

    private static bool AllPartsKeyUsable(
        EntityModel entity,
        IReadOnlyList<string> members,
        KeyResolution<EntityModel> resolution,
        ReferenceTargets targets
    )
    {
        foreach (var member in members)
        {
            if (entity.Properties.FirstOrDefault(x => x.Name == member) is { } property)
            {
                if (
                    property.IsNullable
                    || property.IsValueCollection
                    || !GoodbType.From(property.DslType).CanIdentify
                )
                {
                    return false;
                }

                continue;
            }

            var refName = PartName.MemberOf(member);

            if (
                EntityColumns.ToOne(entity).FirstOrDefault(x => x.Name == refName)
                is not { } reference
            )
            {
                return false;
            }

            if (!reference.IsRequired)
            {
                return false;
            }

            var target = targets.Target(reference);

            if (target is null)
            {
                return false;
            }

            var resolved = resolution.ColumnsOf(entity, reference, target);

            if (resolved.Problem is not null)
            {
                return false;
            }

            var named = PartName.Named(member, resolved.Columns).ToList();

            if (
                named.Count == 0
                || named.Any(x => x.HolderIsNullable || !GoodbType.From(x.DslType).CanIdentify)
            )
            {
                return false;
            }
        }

        return true;
    }
}
