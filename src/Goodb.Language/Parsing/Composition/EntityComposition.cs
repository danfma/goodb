using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Parsing.Composition;

/// <summary>
/// Composes into each entity of one file what it extends (012, 035), from the declarations that came before it.
/// </summary>
internal sealed class EntityComposition(TokenStream tokens, ModuleNames names)
{
    // Bases must precede their use, which also makes a cycle impossible: a forward or self reference is not found.
    private readonly Dictionary<string, EntityModel> _declared = new(System.StringComparer.Ordinal);

    // The traits of this file that are refused (ORM323).
    private readonly HashSet<string> _refusedTraits = new(System.StringComparer.Ordinal);

    /// <summary>Whether something of the file extends a refused trait, and so is left without its members.</summary>
    public bool ExtendsRefusedTrait { get; private set; }

    /// <summary>The traits and abstract entities declared so far, which what follows may extend.</summary>
    public IReadOnlyList<string> Extensible =>
        [.. _declared.Values.Where(x => x.IsTemplate).Select(x => x.Name)];

    /// <summary>
    /// The members of an entity: what each base brings, then its own, in one table. A duplicate member name is ORM034.
    /// What a trait declares is taken once, however it is reached.
    /// </summary>
    public EntityMembers Compose(
        string entity,
        EntityKind kind,
        Token nameToken,
        IReadOnlyList<string> extends,
        EntityMembers own
    )
    {
        var extendsRefused = extends.Any(_refusedTraits.Contains);
        ExtendsRefusedTrait |= extendsRefused;

        var composed = new EntityMembers
        {
            LacksInheritedMembers =
                extendsRefused
                || extends.Any(x =>
                    _declared.TryGetValue(x, out var extended) && extended.LacksMembers
                ),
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

            composed.Constraints.AddRange(
                from.Constraints.Where(x => x.Trait is null || !composed.Constraints.Contains(x))
            );

            composed.Policies.AddRange(
                from.Policies.Where(x => x.Trait is null || !composed.Policies.Contains(x))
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

        foreach (var baseName in extends)
        {
            // What holds the name of a refused trait is not what was meant to be extended.
            if (_refusedTraits.Contains(baseName) && names.RefusedTraits.Contains(baseName))
            {
                continue;
            }

            if (!_declared.TryGetValue(baseName, out var baseEntity))
            {
                ReportConflict(entity, $"unknown or not-yet-declared base '{baseName}'", nameToken);

                continue;
            }

            if (!kind.MayExtend(baseEntity.Kind))
            {
                ReportConflict(
                    entity,
                    $"a trait extends traits alone, and '{baseName}' is an {baseEntity.Kind.Noun()}",
                    nameToken
                );

                continue;
            }

            Add(EntityMembers.Of(baseEntity), isInherited: true);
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

    private void ReportConflict(string entity, string detail, Token at) =>
        tokens.Report(
            DiagnosticDescriptors.InheritanceConflict,
            tokens.LocationOf(at),
            entity,
            detail
        );
}
