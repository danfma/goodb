using System.Collections.Generic;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Projects;

/// <summary>What a module means by the name of a type, from what the files declare.</summary>
/// <param name="files">What each file declares.</param>
/// <param name="entities">The entities of every module.</param>
internal sealed class DeclaredTypes(IReadOnlyList<FileDeclarations> files, ProjectEntities entities)
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, NameHolder>> _holders =
        ProjectNames.HoldersByModule(files);

    private readonly DeclarationIndex _index = new(
        files.SelectMany(x =>
            x.Named.Select(n => (x.ModuleName, n.Name))
                .Concat(x.Aliases.Select(a => (x.ModuleName, a.Name)))
        )
    );

    public (NameKind Kind, LocationInfo? Declaration)? TypeOf(string module, string written)
    {
        if (TypeMap.TryMap(written, out _))
        {
            return (NameKind.ValueType, null);
        }

        var entity = EntityOf(module, written);

        if (
            _holders.TryGetValue(module, out var ofModule)
            && ofModule.TryGetValue(written, out var holder)
        )
        {
            // An entity of another module may have the name of a scalar, and says nothing about where the scalar is.
            return holder.Kind is NameKind.Alias or NameKind.Scalar or NameKind.Struct
                ? (holder.Kind, holder.Location)
                : (holder.Kind, entity?.NameLocation ?? holder.Location);
        }

        return entity is null ? Elsewhere(module, written) : (NameKind.Entity, entity.NameLocation);
    }

    /// <summary>The entity, abstract entity or trait that a module means by a name.</summary>
    public EntityModel? EntityOf(string module, string name) =>
        entities.Referred(module, name)?.Model;

    // A scalar or an alias of another module, by its name alone or with its module (049).
    private (NameKind Kind, LocationInfo? Declaration)? Elsewhere(string module, string written)
    {
        var meant = _index.Meant(written, module);

        return meant.Module is { } owner && _holders[owner].TryGetValue(meant.Name, out var holder)
            ? (holder.Kind, holder.Location)
            : null;
    }
}
