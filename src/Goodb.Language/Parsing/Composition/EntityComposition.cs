using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>
/// Composes into each entity of one file what it extends (012, 035), from the declarations that came before it, and
/// else from those of the other files (049).
/// </summary>
internal sealed class EntityComposition(TokenStream tokens, ModuleNames names, FileImports imports)
{
    // Within one file a base precedes its use; a cycle through files is reported (ORM435).
    private readonly Dictionary<string, EntityModel> _declared = new(System.StringComparer.Ordinal);

    // The traits of this file that are refused (ORM323).
    private readonly HashSet<string> _refusedTraits = new(System.StringComparer.Ordinal);

    /// <summary>Whether something of the file extends a refused trait, and so is left without its members.</summary>
    public bool ExtendsRefusedTrait { get; private set; }

    /// <summary>The traits of this file declared so far, which a record may extend (055).</summary>
    public IReadOnlyList<string> TraitsOfThisFile =>
        [.. _declared.Values.Where(x => x.Kind == EntityKind.Trait).Select(x => x.Name)];

    /// <summary>The traits and abstract entities declared so far, which what follows may extend.</summary>
    public IReadOnlyList<string> Extensible =>
        [
            .. _declared.Values.Where(x => x.IsTemplate).Select(x => x.Name),
            .. imports.Entities.Where(x => x.Entity.IsTemplate).Select(x => x.Written),
        ];

    /// <summary>
    /// The members of an entity: what each base brings, then its own, in one table. A duplicate member name is ORM034.
    /// What a trait declares is taken once, however it is reached.
    /// </summary>
    public EntityMembers Compose(
        string entity,
        EntityKind kind,
        Token nameToken,
        IReadOnlyList<ExtendedBase> extends,
        EntityMembers own,
        string module,
        string extender = "a trait",
        bool ofThisFileAlone = false
    )
    {
        var extendsRefused = extends.Any(x => _refusedTraits.Contains(x.Name));
        ExtendsRefusedTrait |= extendsRefused;

        var composed = new EntityMembers
        {
            LacksInheritedMembers =
                extendsRefused || extends.Any(x => Find(x.Name) is { LacksMembers: true }),
        };

        var claimed = new Dictionary<string, string?>(System.StringComparer.Ordinal);

        void Add(EntityMembers from, bool isInherited)
        {
            foreach (var property in from.Properties)
            {
                if (Claim(property.Name, property.Trait, isInherited))
                {
                    composed.Properties.Add(property);
                }
            }

            foreach (var reference in from.References)
            {
                if (Claim(reference.Name, reference.Trait, isInherited))
                {
                    composed.References.Add(reference);
                }
            }

            foreach (var collection in from.Collections)
            {
                if (Claim(collection.Name, collection.Trait, isInherited))
                {
                    composed.Collections.Add(collection);
                }
            }

            composed.Constraints.AddRange(
                from.Constraints.Where(x => x.Trait is null || !composed.Constraints.Contains(x))
            );

            composed.Policies.AddRange(
                from.Policies.Where(x => x.Trait is null || !composed.Policies.Contains(x))
            );

            composed.Indexes.AddRange(
                from.Indexes.Where(x => x.Trait is null || !composed.Indexes.Contains(x))
            );
        }

        bool Claim(string member, string? trait, bool isInherited)
        {
            if (!claimed.TryGetValue(member, out var holder))
            {
                claimed.Add(member, trait);

                return true;
            }

            if (!isInherited || trait is null || holder != trait)
            {
                ReportConflict(entity, $"duplicate member '{member}'", nameToken);
            }

            return false;
        }

        foreach (var extended in extends)
        {
            var baseName = extended.Name;

            // What holds the name of a refused trait is not what was meant to be extended.
            if (_refusedTraits.Contains(baseName) && names.RefusedTraits.Contains(baseName))
            {
                continue;
            }

            // A record takes the traits of its file alone (055).
            var found = ofThisFileAlone && !_declared.ContainsKey(baseName) ? null : Find(baseName);

            if (found is not { } baseEntity)
            {
                ReportUnknownBase(entity, baseName, nameToken);

                continue;
            }

            if (baseEntity.IsExternal)
            {
                tokens.Report(
                    DiagnosticDescriptors.ExtendingExternal,
                    tokens.LocationOf(nameToken),
                    entity,
                    baseName
                );

                continue;
            }

            if (!kind.MayExtend(baseEntity.Kind))
            {
                ReportConflict(
                    entity,
                    $"{extender} extends traits alone, and '{baseName}' is an {baseEntity.Kind.Noun()}",
                    nameToken
                );

                continue;
            }

            var inherited = EntityMembers.Of(baseEntity);
            SchemaCallModules.Name(inherited, baseEntity.Module!);
            Add(inherited, isInherited: true);

            composed.InheritedSessionReads.AddRange(
                InheritedSessionReads.Of(baseEntity, extended.Location, module)
            );
        }

        Add(own, isInherited: false);

        return composed;
    }

    /// <summary>
    /// Makes an entity something that later ones may extend. A trait with a name that something else has is refused for
    /// it (ORM323), and takes nothing over.
    /// </summary>
    /// <returns>Whether it is declared.</returns>
    public bool Declare(EntityModel entity)
    {
        if (
            entity.Kind == EntityKind.Trait
            && (_declared.ContainsKey(entity.Name) || names.RefusedTraits.Contains(entity.Name))
        )
        {
            _refusedTraits.Add(entity.Name);

            return false;
        }

        _declared[entity.Name] = entity;

        return true;
    }

    private EntityModel? Find(string name) =>
        _declared.TryGetValue(name, out var declared)
            ? declared
            : imports.Entities.FirstOrDefault(x => x.Written == name)?.Entity;

    private void ReportUnknownBase(string entity, string baseName, Token at)
    {
        if (imports.Circular.Contains(baseName))
        {
            tokens.Report(
                DiagnosticDescriptors.CircularExtending,
                tokens.LocationOf(at),
                entity,
                baseName
            );
        }
        else if (imports.Ambiguous.FirstOrDefault(x => x.Written == baseName) is { } ambiguous)
        {
            tokens.Report(
                AmbiguousName.Told(tokens.LocationOf(at), entity, baseName, ambiguous.Modules)
            );
        }
        else
        {
            ReportConflict(entity, $"unknown or not-yet-declared base '{baseName}'", at);
        }
    }

    private void ReportConflict(string entity, string detail, Token at) =>
        tokens.Report(
            DiagnosticDescriptors.InheritanceConflict,
            tokens.LocationOf(at),
            entity,
            detail
        );
}
