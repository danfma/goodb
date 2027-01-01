using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// The files of a project that a file reaches: those of its module, those of every module that one of them names,
/// or whose declaration it names alone, and those of every module that extends a type. To check these says of the file what a check of the whole project says, for a
/// small part of its cost.
/// </summary>
/// <remarks>
/// What a file declares and names is what the build reads of it before any other (<see cref="FileDeclarations"/>), so a
/// new kind of declaration is here once it is there. A name is known by its text alone, so a row whose alias is the name
/// of a module reaches one too many. Whether one is missing is what <c>CompletionAcceptanceTests</c> asks over a sample. What two modules that do
/// not name each other say together, as two tables of one name, is not told.
/// </remarks>
internal sealed class ProjectReach
{
    private static readonly Regex Extension = new(@"^\s*extension\s", RegexOptions.Multiline);

    private readonly IReadOnlyList<(ProjectFile File, string Module)> _files;

    private readonly DeclarationIndex _types;

    // Once more alone, as a unit looks for an entity among them, whatever else its module calls by the name. It is asked
    // of the file that is judged and not of what it reaches, whose units say nothing of it.
    private readonly DeclarationIndex _entities;

    private readonly IReadOnlyList<string> _extending;

    private readonly Dictionary<string, HashSet<string>> _namedByModule;

    public ProjectReach(IReadOnlyList<ProjectFile> files)
    {
        var declarations = files.Select(DeclarationsOf).ToList();

        _files = [.. files.Zip(declarations, (file, declared) => (file, declared.ModuleName))];

        // What a file may name without its module: not a function, nor a session value, which is of its module alone.
        var named = declarations
            .SelectMany(
                x => x.Named.Where(y => y.Kind != DeclaredName.Function),
                (file, x) => (x.Kind, Declared: (file.ModuleName, x.Name))
            )
            .ToList();

        var aliases = declarations.SelectMany(
            x => x.Aliases,
            (file, x) => (file.ModuleName, x.Name)
        );

        _types = new DeclarationIndex(named.Select(x => x.Declared).Concat(aliases));

        _entities = new DeclarationIndex(
            named.Where(x => x.Kind == DeclaredName.Entity).Select(x => x.Declared)
        );

        // The members that an extension (106) computes are of its type wherever that is, and no file names them.
        _extending =
        [
            .. _files
                .Where(x => Extension.IsMatch(x.File.Text))
                .Select(x => x.Module)
                .Distinct(StringComparer.Ordinal),
        ];

        _namedByModule = declarations
            .GroupBy(x => x.ModuleName, StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => x.SelectMany(y => NamedIn(y, _types)).ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal
            );
    }

    /// <summary>
    /// What <paramref name="changed"/> reaches, in the order of the project, with its text in place of what the project
    /// has at its path.
    /// </summary>
    public IReadOnlyList<ProjectFile> Of(ProjectFile changed)
    {
        var declarations = DeclarationsOf(changed);
        var reached = new HashSet<string>(StringComparer.Ordinal);

        var waiting = new Queue<string>([
            declarations.ModuleName,
            .. NamedIn(declarations, _types),
            .. NamedIn(declarations, _entities),
            .. _extending,
        ]);

        while (waiting.TryDequeue(out var module))
        {
            if (!_namedByModule.TryGetValue(module, out var namedThere) || !reached.Add(module))
            {
                continue;
            }

            foreach (var named in namedThere)
            {
                waiting.Enqueue(named);
            }
        }

        return
        [
            .. _files
                .Where(x => x.File.Path == changed.Path || reached.Contains(x.Module))
                .Select(x => x.File.Path == changed.Path ? changed : x.File),
        ];
    }

    private static IEnumerable<string> NamedIn(FileDeclarations file, DeclarationIndex declared) =>
        file.Mentions.SelectMany(x => ModulesMeantBy(x, file.ModuleName, declared));

    // The module written in front of the name, whether or not it declares it; and else the module that declares it, or
    // each of them when the file does not say which.
    private static IReadOnlyList<string> ModulesMeantBy(
        string written,
        string from,
        DeclarationIndex declared
    )
    {
        if (QualifiedTypeName.Parse(written).Module is { } module)
        {
            return [module];
        }

        var meant = declared.Meant(written, from);

        return meant.Candidates ?? (meant.Module is { } only ? [only] : []);
    }

    private static FileDeclarations DeclarationsOf(ProjectFile file) =>
        FileDeclarations.Read(file.Path, file.Text);
}
