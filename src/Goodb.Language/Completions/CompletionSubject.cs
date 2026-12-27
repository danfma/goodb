using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// The project as the text that is asked about sees it: the names of its module, its entities, and the comments of what is
/// declared.
/// </summary>
internal sealed class CompletionSubject(
    ProjectEntities entities,
    ModuleNames names,
    string module,
    string path,
    IReadOnlyList<FileDeclarations> files,
    System.Func<string, string?> textOf,
    DeclarationComments comments
)
{
    public ProjectEntities Entities => entities;

    public ModuleNames Names => names;

    public string Module => module;

    /// <summary>The file that is asked about.</summary>
    public string Path => path;

    public EntityCatalog Catalog { get; } = new(entities, string.Empty);

    public IReadOnlyList<string> ScalarsOfModule() =>
        [
            .. files
                .Where(x => x.ModuleName == module)
                .SelectMany(x => x.Named)
                .Where(x => x.Kind == DeclaredName.Scalar)
                .Select(x => x.Name),
        ];

    /// <summary>The scalars of the module over one of <paramref name="bases"/>, whatever file declares them.</summary>
    public IReadOnlyList<string> ScalarsOfModule(IEnumerable<string> bases) =>
        [
            .. files
                .Where(x => x.ModuleName == module)
                .SelectMany(x => x.Scalars)
                .Where(x => bases.Contains(SessionResolution.BaseOfScalar(x.Base, names)))
                .Select(x => x.Name),
        ];

    /// <summary>The scalars of the module that a unit may type a parameter by (045).</summary>
    public IReadOnlyList<string> CSharpScalarsOfModule() =>
        [
            .. files
                .Where(x => x.ModuleName == module)
                .SelectMany(x => x.Scalars)
                .Where(x => x.CSharp is not null && !x.IsCSharpRefused)
                .Select(x => x.Name),
        ];

    /// <summary>The session values of the module (041), as their files declare them.</summary>
    public IEnumerable<SessionDeclaration> SessionValues =>
        files.Where(x => x.ModuleName == module).SelectMany(x => x.Sessions);

    /// <summary>Where a scalar or an alias of the module is declared.</summary>
    public LocationInfo? DeclarationOf(string name) =>
        files
            .Where(x => x.ModuleName == module)
            .SelectMany(x =>
                x.Named.Where(n => n.Name == name)
                    .Select(n => n.Location)
                    .Concat(x.Aliases.Where(a => a.Name == name).Select(a => a.Location))
            )
            .FirstOrDefault();

    /// <summary>The comment above the declaration of the name at <paramref name="name"/>.</summary>
    public string? CommentOf(LocationInfo? name) =>
        name is not null && textOf(name.FilePath) is { } text
            ? comments.Above(name, text, entities.Settings.Naming)
            : null;
}
