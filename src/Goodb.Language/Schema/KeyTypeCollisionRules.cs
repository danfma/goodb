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
    private ClashingKey(KeyClashKind kind, string @namespace, string entityName, string typeName)
    {
        Kind = kind;
        Namespace = @namespace;
        EntityName = entityName;
        TypeName = typeName;
    }

    public KeyClashKind Kind { get; }

    public string Namespace { get; }

    public string EntityName { get; }

    public string TypeName { get; }

    public static ClashingKey ForEntityKey(string @namespace, string entityName, string typeName) =>
        new(KeyClashKind.EntityKey, @namespace, entityName, typeName);

    public static ClashingKey ForKeyExtensions(string @namespace, string typeName) =>
        new(KeyClashKind.KeyExtensions, @namespace, string.Empty, typeName);
}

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

    /// <summary>Key declarations that must be skipped during emission to avoid cascading C# errors.</summary>
    public static HashSet<ClashingKey> Skipped(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    ) => [.. new CollisionCheck(schemas, settings).Run().Select(x => x.Clashing)];

    private sealed record KeyTypeCollision(DiagnosticInfo? Diagnostic, ClashingKey Clashing);

    private sealed record DeclaredEntity(string Namespace, SchemaModel Schema, EntityModel Entity);

    private sealed record DeclaredRecord(string Namespace, RecordModel Record);

    private sealed class CollisionCheck(
        IReadOnlyList<SchemaModel> schemas,
        ProjectSettings settings
    )
    {
        private readonly NamespaceIndex _index = NamespaceIndex.Build(schemas, settings);
        private readonly Dictionary<(string Namespace, string Name), string> _seenKeyTypes = [];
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
            var clashing = ClashingKey.ForEntityKey(entry.Namespace, entityName, primaryName);

            // Composite-PK <Entity>Key colliding with an entity reports ORM343 and still suppresses emission.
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
                    clashing
                );
            }

            foreach (
                var collision in CheckKeyTypeName(
                    entry.Namespace,
                    entityName,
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
                yield return new KeyTypeCollision(Diagnostic: null, clashing);
            }
        }

        private IEnumerable<KeyTypeCollision> CheckAlternateKey(
            DeclaredEntity entry,
            DeclaredAlternateKey alternate,
            LocationInfo entityLocation
        )
        {
            var entityName = entry.Entity.Name;
            var keyName = alternate.KeyType.Name;

            foreach (
                var collision in CheckKeyTypeName(
                    entry.Namespace,
                    entityName,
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
                yield return new KeyTypeCollision(
                    Diagnostic: null,
                    ClashingKey.ForEntityKey(entry.Namespace, entityName, keyName)
                );
            }
        }

        private IEnumerable<KeyTypeCollision> CheckKeyTypeName(
            string @namespace,
            string entityName,
            string keyName,
            LocationInfo location,
            bool checkEntities
        )
        {
            var clashing = ClashingKey.ForEntityKey(@namespace, entityName, keyName);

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
                    clashing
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
                    clashing
                );
            }

            if (_seenKeyTypes.TryGetValue((@namespace, keyName), out var previousOwner))
            {
                var other =
                    previousOwner == entityName
                        ? $"another key of '{entityName}'"
                        : $"a key type of '{previousOwner}'";

                yield return new KeyTypeCollision(
                    new DiagnosticInfo(
                        DiagnosticDescriptors.KeyTypeNameCollision,
                        location,
                        new EquatableArray<string>([keyName, entityName, other])
                    ),
                    clashing
                );
            }
            else
            {
                _seenKeyTypes[(@namespace, keyName)] = entityName;
            }
        }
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

                    return schema
                        .Entities.Where(e => !e.IsTemplate)
                        .Select(entity => new DeclaredEntity(ns, schema, entity));
                })
                .ToList();

            var records = firstSchemas
                .SelectMany(schema =>
                {
                    var ns = settings.NamespaceOf(schema.FilePath, schema.ModuleName);

                    return schema.Records.Select(record => new DeclaredRecord(ns, record));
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
