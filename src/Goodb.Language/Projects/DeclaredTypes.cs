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
            return holder.Kind is NameKind.Alias or NameKind.Scalar
                ? (holder.Kind, holder.Location)
                : (holder.Kind, entity?.NameLocation ?? holder.Location);
        }

        // What another module declares is reached only by the name of an entity.
        return entity is null ? null : (NameKind.Entity, entity.NameLocation);
    }

    /// <summary>The entity, abstract entity or trait that a module means by a name.</summary>
    public EntityModel? EntityOf(string module, string name) =>
        (
            entities.Template(module, name)
            ?? entities.Repeated(module, name)
            ?? entities.Meant(name, module)
        )?.Model;
}
