using System.Collections.Generic;
using System.Linq;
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
    public (NameKind Kind, LocationInfo? Declaration)? TypeOf(string module, string written)
    {
        if (TypeMap.TryMap(written, out _))
        {
            return (NameKind.ValueType, null);
        }

        var ofModule = files.Where(x => x.ModuleName == module).ToList();

        if (ofModule.SelectMany(x => x.Aliases).FirstOrDefault(x => x.Name == written) is { } alias)
        {
            return (NameKind.Alias, alias.Location);
        }

        // The name of a function is of no type. What another module declares is reached only by the name of an entity.
        var declared =
            ofModule
                .SelectMany(x => x.Named)
                .FirstOrDefault(x => x.Name == written && x.Kind != DeclaredName.Function)
            ?? (
                EntityOf(module, written) is null
                    ? null
                    : files
                        .SelectMany(x => x.Named)
                        .FirstOrDefault(x => x.Name == written && x.Kind == DeclaredName.Entity)
            );

        if (declared is null)
        {
            return null;
        }

        // An entity of another module may have the name of a scalar, and says nothing about where the scalar is.
        var location =
            declared.Kind == DeclaredName.Scalar
                ? declared.Location
                : EntityOf(module, written)?.NameLocation ?? declared.Location;

        return (KindOf(declared.Kind), location);
    }

    /// <summary>The entity, abstract entity or trait that a module means by a name.</summary>
    public EntityModel? EntityOf(string module, string name) =>
        (
            entities.Template(module, name)
            ?? entities.Repeated(module, name)
            ?? entities.Meant(name, module)
        )?.Model;

    private static NameKind KindOf(DeclaredName kind) =>
        kind switch
        {
            DeclaredName.Entity => NameKind.Entity,
            DeclaredName.Scalar => NameKind.Scalar,
            DeclaredName.Trait => NameKind.Trait,
            _ => throw new System.NotSupportedException($"Unknown declaration: {kind}"),
        };
}
