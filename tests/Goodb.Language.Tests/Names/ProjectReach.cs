using System.Text.RegularExpressions;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>
/// The files of a project that a file reaches: those of its module, and those of every module that one of them names,
/// or whose type it names alone. To check these says of the file what a check of the whole project says, for a small
/// part of its cost.
/// </summary>
/// <remarks>
/// It reads words and not the language, so an alias of a row or a comment may reach a module too many. Whether one is
/// missing is what <c>CompletionAcceptanceTests</c> asks over a sample. What two modules that do not name each other
/// say together, as two tables of one name, is not told.
/// </remarks>
internal sealed partial class ProjectReach
{
    private readonly IReadOnlyList<ProjectFile> _files;
    private readonly ILookup<string, ProjectFile> _byModule;
    private readonly ILookup<string, string> _modulesByType;
    private readonly Dictionary<string, HashSet<string>> _namedByModule;

    public ProjectReach(IReadOnlyList<ProjectFile> files)
    {
        _files = files;
        _byModule = files.ToLookup(x => ModuleOf(x.Text), StringComparer.Ordinal);

        _modulesByType = files
            .SelectMany(x =>
                TypeDeclaration()
                    .Matches(x.Text)
                    .Select(y => (Type: y.Groups[1].Value, Module: ModuleOf(x.Text)))
            )
            .Distinct()
            .ToLookup(x => x.Type, x => x.Module, StringComparer.Ordinal);

        _namedByModule = _byModule.ToDictionary(
            x => x.Key,
            x => x.SelectMany(y => NamedIn(y.Text)).ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal
        );
    }

    /// <summary>
    /// What <paramref name="changed"/> reaches, in the order of the project, with its text in place of what the project
    /// has at its path.
    /// </summary>
    public IReadOnlyList<ProjectFile> Of(ProjectFile changed)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Queue<string>([ModuleOf(changed.Text), .. NamedIn(changed.Text)]);

        while (waiting.TryDequeue(out var module))
        {
            if (!_byModule.Contains(module) || !reached.Add(module))
            {
                continue;
            }

            foreach (var named in _namedByModule[module])
            {
                waiting.Enqueue(named);
            }
        }

        return
        [
            .. _files
                .Where(x => x.Path == changed.Path || reached.Contains(ModuleOf(x.Text)))
                .Select(x => x.Path == changed.Path ? changed : x),
        ];
    }

    // A type of the module itself is the one that its name alone means there.
    private IEnumerable<string> NamedIn(string text)
    {
        var own = ModuleOf(text);

        return Qualifier()
            .Matches(text)
            .Select(x => x.Value)
            .Concat(
                TypeAlone()
                    .Matches(text)
                    .Select(x => _modulesByType[x.Value])
                    .Where(x => !x.Contains(own, StringComparer.Ordinal))
                    .SelectMany(x => x)
            )
            .Distinct(StringComparer.Ordinal);
    }

    private static string ModuleOf(string text) => Module().Match(text).Groups[1].Value;

    [GeneratedRegex(@"(?m)^\s*module\s+(\w+)")]
    private static partial Regex Module();

    [GeneratedRegex(@"\b(?:entity|trait|scalar|alias|record)\s+(\w+)")]
    private static partial Regex TypeDeclaration();

    [GeneratedRegex(@"(?<![\w.])\w+(?=\s*(\.|::))")]
    private static partial Regex Qualifier();

    [GeneratedRegex(@"(?<![\w.])[A-Z]\w*")]
    private static partial Regex TypeAlone();
}
