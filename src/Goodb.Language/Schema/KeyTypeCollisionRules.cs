using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;

namespace Goodb.SourceGeneration.Schema;

/// <summary>What kind of generated key declaration collides with another type in the same namespace (086).</summary>
internal enum KeyClashKind
{
    /// <summary>An entity's <c>&lt;Entity&gt;Key</c> or <c>&lt;Entity&gt;By&lt;Parts&gt;</c> struct.</summary>
    EntityKey,

    /// <summary>A module's <c>{Module}KeyExtensions</c> static class.</summary>
    KeyExtensions,
}

/// <summary>One generated key declaration that must be suppressed from emission because its name collides (086).</summary>
internal readonly record struct ClashingKey
{
    private ClashingKey(
        KeyClashKind kind,
        string @namespace,
        string schemaPath,
        string entityName,
        string typeName
    )
    {
        Kind = kind;
        Namespace = @namespace;
        SchemaPath = schemaPath;
        EntityName = entityName;
        TypeName = typeName;
    }

    public KeyClashKind Kind { get; }

    public string Namespace { get; }

    /// <summary>The file of the entity: two modules may give one namespace an entity of one name each.</summary>
    public string SchemaPath { get; }

    public string EntityName { get; }

    public string TypeName { get; }

    public static ClashingKey ForEntityKey(
        string @namespace,
        string schemaPath,
        string entityName,
        string typeName
    ) => new(KeyClashKind.EntityKey, @namespace, schemaPath, entityName, typeName);

    public static ClashingKey ForKeyExtensions(string @namespace, string typeName) =>
        new(KeyClashKind.KeyExtensions, @namespace, string.Empty, string.Empty, typeName);
}

/// <summary>What the collisions of the key types leave out.</summary>
/// <param name="Types">The entities and records.</param>
/// <param name="Keys">The key types, and the classes of their extensions.</param>
internal sealed record WithheldKeys(
    IReadOnlyList<WithheldType> Types,
    IReadOnlyList<ClashingKey> Keys
);

/// <summary>
/// Detects and suppresses collisions between generated key types (<c>&lt;Entity&gt;Key</c>,
/// <c>&lt;Entity&gt;By&lt;Parts&gt;</c>, <c>{Module}KeyExtensions</c>) and other entities, records, key types, or
/// self-named key members in one pass (040, 086).
/// </summary>
internal static class KeyTypeCollisionRules
{
    /// <summary>Diagnostics (<c>ORM343</c>, <c>ORM632</c>, <c>ORM131</c>) for all key type name collisions.</summary>
    public static IEnumerable<DiagnosticInfo> Diagnostics(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) =>
        new CollisionCheck(schemas, settings)
            .Run()
            .Select(x => x.Diagnostic)
            .OfType<DiagnosticInfo>();

    /// <summary>
    /// What is not generated where a key type has the name of another type. An entity or a record of that name gives way
    /// to the key, which the entities that refer to it hold. Of two keys the later one gives way, and with it its entity
    /// and what holds it (#251).
    /// </summary>
    public static WithheldKeys Withheld(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    )
    {
        var collisions = new CollisionCheck(schemas, settings).Run().ToList();
        var keys = collisions.Select(x => x.Clashing).OfType<ClashingKey>().ToList();

        return new WithheldKeys(
            [
                .. collisions.Select(x => x.Taken).OfType<WithheldType>(),
                .. OwnersAndHoldersOf(keys, schemas, settings),
            ],
            keys
        );
    }

    private static IEnumerable<WithheldType> OwnersAndHoldersOf(
        IReadOnlyList<ClashingKey> keys,
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    )
    {
        var ofEntities = keys.Where(x => x.Kind == KeyClashKind.EntityKey).ToList();

        if (ofEntities.Count == 0)
        {
            return [];
        }

        var holders = KeyHolders.Of(
            [.. EntityDeclarations.FirstOfEach(schemas)],
            settings,
            held =>
                ofEntities.Any(x =>
                    x.TypeName == held.KeyType.Name
                    && x.EntityName == held.Target.Name
                    && x.SchemaPath == held.TargetFile
                )
        );

        return ofEntities
            .Select(x => new WithheldType(DeclaredTypeKind.Entity, x.SchemaPath, x.EntityName))
            .Concat(holders);
    }

    // One of the two gives way, or neither where the two keys are of one entity, which has one type for both.
    private sealed record KeyTypeCollision(
        DiagnosticInfo? Diagnostic,
        ClashingKey? Clashing = null,
        WithheldType? Taken = null
    );

    private sealed record DeclaredEntity(string Namespace, SchemaModel Schema, EntityModel Entity);

    private sealed record DeclaredRecord(string Namespace, SchemaModel Schema, RecordModel Record);

    private sealed class CollisionCheck(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    )
    {
        private readonly NamespaceIndex _index = NamespaceIndex.Build(schemas, settings);

        private readonly Dictionary<
            (string Namespace, string Name),
            DeclaredEntity
        > _seenKeyTypes = [];

        private readonly HashSet<(string Namespace, string Name)> _checkedExtensions = [];

        public IEnumerable<KeyTypeCollision> Run()
        {
            foreach (var entry in _index.Entities)
            {
                foreach (var collision in CheckEntity(entry))
                {
                    yield return collision;
                }
            }
        }

        private IEnumerable<KeyTypeCollision> CheckEntity(DeclaredEntity entry)
        {
            var entity = entry.Entity;
            var entityLocation = entity.NameLocation ?? EntityDeclarations.FileOf(entry.Schema);
            var isComposite = EntityColumns.HasCompositeKey(entity);
            var primary = ReferenceKeyTypes.PrimaryKeyOf(entity, _index.Targets, settings.Naming);

            var primaryName =
                primary?.Name ?? (isComposite ? EntityKeyProperties.TypeName(entity.Name) : null);

            if (primary is not null)
            {
                foreach (var collision in CheckKeyExtensions(entry))
                {
                    yield return collision;
                }
            }

            if (primaryName is not null)
            {
                foreach (
                    var collision in CheckPrimaryKey(
                        entry,
                        primaryName,
                        primary,
                        isComposite,
                        entityLocation
                    )
                )
                {
                    yield return collision;
                }
            }

            foreach (
                var alternate in ReferenceKeyTypes.DeclaredAlternateKeysOf(
                    entity,
                    _index.Targets,
                    settings.Naming
                )
            )
            {
                foreach (var collision in CheckAlternateKey(entry, alternate, entityLocation))
                {
                    yield return collision;
                }
            }
        }

        private IEnumerable<KeyTypeCollision> CheckKeyExtensions(DeclaredEntity entry)
        {
            var extensionsName = ReferenceKeyTypes.KeyExtensionsTypeName(entry.Schema.ModuleName);

            if (!_checkedExtensions.Add((entry.Namespace, extensionsName)))
            {
                yield break;
            }

            var clashing = ClashingKey.ForKeyExtensions(entry.Namespace, extensionsName);

            if (
                _index.EntitiesByName.TryGetValue((entry.Namespace, extensionsName), out var entity)
            )
            {
                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.RepeatedTypeName,
                        entity.Entity.NameLocation ?? EntityDeclarations.FileOf(entity.Schema),
                        new EquatableArray<string>([
                            extensionsName,
                            $"the entity '{entity.Entity.Name}'",
                            "the key extensions class of the module",
                        ])
                    ),
                    clashing
                );
            }

            if (_index.RecordsByName.TryGetValue((entry.Namespace, extensionsName), out var record))
            {
                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.RepeatedTypeName,
                        record.Record.Location,
                        new EquatableArray<string>([
                            extensionsName,
                            $"the record '{record.Record.Name}'",
                            "the key extensions class of the module",
                        ])
                    ),
                    clashing
                );
            }
        }

        private IEnumerable<KeyTypeCollision> CheckPrimaryKey(
            DeclaredEntity entry,
            string primaryName,
            EntityKeyType? primary,
            bool isComposite,
            LocationInfo entityLocation
        )
        {
            var entityName = entry.Entity.Name;

            // Composite-PK <Entity>Key colliding with an entity reports ORM343.
            if (
                isComposite
                && _index.EntitiesByName.TryGetValue(
                    (entry.Namespace, primaryName),
                    out var clashed
                )
            )
            {
                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.NameOfAKeyType,
                        clashed.Entity.NameLocation ?? EntityDeclarations.FileOf(clashed.Schema),
                        new EquatableArray<string>([clashed.Entity.Name, entityName])
                    ),
                    Taken: EntityOf(clashed)
                );
            }

            foreach (
                var collision in CheckKeyTypeName(
                    entry,
                    primaryName,
                    entityLocation,
                    checkEntities: !isComposite
                )
            )
            {
                yield return collision;
            }

            if (
                primary is not null
                && (
                    ReferenceKeyTypes.HasSelfNamedPart(primary)
                    || ReferenceKeyTypes.HasDuplicatePartNames(primary)
                )
            )
            {
                yield return new KeyTypeCollision(Diagnostic: null, KeyOf(entry, primaryName));
            }
        }

        private IEnumerable<KeyTypeCollision> CheckAlternateKey(
            DeclaredEntity entry,
            DeclaredAlternateKey alternate,
            LocationInfo entityLocation
        )
        {
            var keyName = alternate.KeyType.Name;

            foreach (
                var collision in CheckKeyTypeName(
                    entry,
                    keyName,
                    alternate.Location ?? entityLocation,
                    checkEntities: true
                )
            )
            {
                yield return collision;
            }

            if (
                ReferenceKeyTypes.HasSelfNamedPart(alternate.KeyType)
                || ReferenceKeyTypes.HasDuplicatePartNames(alternate.KeyType)
            )
            {
                yield return new KeyTypeCollision(Diagnostic: null, KeyOf(entry, keyName));
            }
        }

        private IEnumerable<KeyTypeCollision> CheckKeyTypeName(
            DeclaredEntity entry,
            string keyName,
            LocationInfo location,
            bool checkEntities
        )
        {
            var @namespace = entry.Namespace;
            var entityName = entry.Entity.Name;

            if (
                checkEntities
                && _index.EntitiesByName.TryGetValue((@namespace, keyName), out var found)
            )
            {
                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.KeyTypeNameCollision,
                        found.Entity.NameLocation ?? EntityDeclarations.FileOf(found.Schema),
                        new EquatableArray<string>([
                            keyName,
                            entityName,
                            $"entity '{found.Entity.Name}'",
                        ])
                    ),
                    Taken: EntityOf(found)
                );
            }

            if (_index.RecordsByName.TryGetValue((@namespace, keyName), out var record))
            {
                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.KeyTypeNameCollision,
                        record.Record.Location,
                        new EquatableArray<string>([
                            keyName,
                            entityName,
                            $"record '{record.Record.Name}'",
                        ])
                    ),
                    Taken: RecordOf(record)
                );
            }

            if (_seenKeyTypes.TryGetValue((@namespace, keyName), out var previousOwner))
            {
                var other =
                    previousOwner.Entity.Name == entityName
                        ? $"another key of '{entityName}'"
                        : $"a key type of '{previousOwner.Entity.Name}'";

                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.KeyTypeNameCollision,
                        location,
                        new EquatableArray<string>([keyName, entityName, other])
                    ),
                    ReferenceEquals(previousOwner, entry) ? null : KeyOf(entry, keyName)
                );
            }
            else
            {
                _seenKeyTypes[(@namespace, keyName)] = entry;
            }
        }

        private static ClashingKey KeyOf(DeclaredEntity owner, string keyName) =>
            ClashingKey.ForEntityKey(
                owner.Namespace,
                owner.Schema.FilePath,
                owner.Entity.Name,
                keyName
            );

        private static WithheldType EntityOf(DeclaredEntity entity) =>
            new(DeclaredTypeKind.Entity, entity.Schema.FilePath, entity.Entity.Name);

        private static WithheldType RecordOf(DeclaredRecord record) =>
            new(DeclaredTypeKind.Record, record.Schema.FilePath, record.Record.Name);
    }

    private sealed class NamespaceIndex(
        ReferenceTargets targets,
        List<DeclaredEntity> entities,
        Dictionary<(string Namespace, string Name), DeclaredEntity> entitiesByName,
        Dictionary<(string Namespace, string Name), DeclaredRecord> recordsByName
    )
    {
        public ReferenceTargets Targets => targets;

        public List<DeclaredEntity> Entities => entities;

        public Dictionary<(string Namespace, string Name), DeclaredEntity> EntitiesByName =>
            entitiesByName;

        public Dictionary<(string Namespace, string Name), DeclaredRecord> RecordsByName =>
            recordsByName;

        public static NamespaceIndex Build(
            IReadOnlyList<SchemaModel> schemas,
            ProjectSettings settings
        )
        {
            var firstSchemas = EntityDeclarations.FirstOfEach(schemas).ToList();
            var targets = ReferenceTargets.Of([.. firstSchemas.SelectMany(x => x.Entities)]);

            var entities = firstSchemas
                .SelectMany(schema =>
                {
                    var ns = settings.NamespaceOf(schema.FilePath, schema.ModuleName);

                    // A view has no key, and a key type may have its name (099).
                    return schema
                        .Entities.Where(e => !e.IsTemplate)
                        .Concat(schema.Views)
                        .Select(entity => new DeclaredEntity(ns, schema, entity));
                })
                .ToList();

            var records = firstSchemas
                .SelectMany(schema =>
                {
                    var ns = settings.NamespaceOf(schema.FilePath, schema.ModuleName);

                    return schema.Records.Select(record => new DeclaredRecord(ns, schema, record));
                })
                .ToList();

            var entitiesByName = entities
                .GroupBy(x => (x.Namespace, x.Entity.Name))
                .ToDictionary(x => x.Key, x => x.First());

            var recordsByName = records
                .GroupBy(x => (x.Namespace, x.Record.Name))
                .ToDictionary(x => x.Key, x => x.First());

            return new NamespaceIndex(targets, entities, entitiesByName, recordsByName);
        }
    }
}
