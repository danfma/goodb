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

    public IReadOnlyList<FileDeclarations> Files => files;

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

    /// <summary>Whether the file declares a <c>record</c> of the name, which a member of another record is typed beside (055).</summary>
    public bool IsRecordOfFile(string name) =>
        Files.Any(x =>
            x.FilePath == Path && x.Named.Any(n => n.Kind == DeclaredName.Record && n.Name == name)
        );

    /// <summary>Whether a file of the module declares a <c>record</c> of the name.</summary>
    public bool IsRecordOfModule(string name) =>
        files.Any(x =>
            x.ModuleName == module
            && x.Named.Any(n => n.Kind == DeclaredName.Record && n.Name == name)
        );

    /// <summary>The scalars of the module that a unit may type a parameter by (045).</summary>
    public IReadOnlyList<string> ScalarsOfUnits() => [.. names.Scalars.Select(x => x.Name)];

    /// <summary>The session values of a module (041), as their files declare them.</summary>
    public IEnumerable<SessionDeclaration> SessionValuesOf(string declaring) =>
        files.Where(x => x.ModuleName == declaring).SelectMany(x => x.Sessions);

    /// <summary>The other modules that declare session values (123), by name.</summary>
    public IEnumerable<string> OtherModulesWithSession =>
        files
            .Where(x => x.ModuleName != module && x.Sessions.Count > 0)
            .Select(x => x.ModuleName)
            .Distinct()
            .OrderBy(x => x, System.StringComparer.Ordinal);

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

    /// <summary>Whether <paramref name="referenceType"/> resolves to a declared entity, template, or record.</summary>
    public bool IsDeclaredNonValueType(string? referenceType)
    {
        if (referenceType is null)
        {
            return false;
        }

        var (declaredModule, name) = QualifiedTypeName.Parse(referenceType);

        if (declaredModule is null && IsScalarOfModule(name))
        {
            return false;
        }

        return entities.Referred(module, referenceType) is not null
            || entities.Record(module, referenceType) is not null
            || IsDeclaredNonValueDeclaration(declaredModule, name);
    }

    /// <summary>The comment above the declaration of the name at <paramref name="name"/>.</summary>
    public string? CommentOf(LocationInfo? name) =>
        name is not null && textOf(name.FilePath) is { } text
            ? comments.Above(name, text, entities.Settings.Naming)
            : null;

    private bool IsScalarOfModule(string name) =>
        files.Any(x =>
            x.ModuleName == module
            && x.Named.Any(n => n.Kind == DeclaredName.Scalar && n.Name == name)
        );

    private bool IsDeclaredNonValueDeclaration(string? declaredModule, string name) =>
        files.Any(x =>
            (declaredModule is null || x.ModuleName == declaredModule)
            && x.Named.Any(n =>
                n.Kind is DeclaredName.Entity or DeclaredName.Trait or DeclaredName.Record
                && n.Name == name
            )
        );
}
