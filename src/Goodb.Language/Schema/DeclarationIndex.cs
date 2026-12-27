using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>Which module a name means, to who writes it in one of them (049).</summary>
/// <param name="Module">The module, or null when none or several may be meant.</param>
/// <param name="Name">The name without a module.</param>
/// <param name="Candidates">The modules, when several declare the name and none of them is the writer's.</param>
internal readonly record struct MeantName(
    string? Module,
    string Name,
    IReadOnlyList<string>? Candidates
)
{
    public bool IsAmbiguous => Candidates is not null;

    public string Qualified => Module is null ? Name : QualifiedTypeName.Join(Module, Name);
}

/// <summary>
/// The modules that declare each name. A name means the declaration of the module that writes it, and else the only one
/// of the project.
/// </summary>
internal sealed class DeclarationIndex
{
    private readonly Dictionary<string, SortedSet<string>> _modules = new(
        System.StringComparer.Ordinal
    );

    public DeclarationIndex(IEnumerable<(string Module, string Name)> declared)
    {
        foreach (var (module, name) in declared)
        {
            if (!_modules.TryGetValue(name, out var modules))
            {
                modules = new SortedSet<string>(System.StringComparer.Ordinal);
                _modules.Add(name, modules);
            }

            modules.Add(module);
        }
    }

    public IEnumerable<string> Names => _modules.Keys;

    public bool Declares(string module, string name) =>
        _modules.TryGetValue(name, out var modules) && modules.Contains(module);

    public IReadOnlyList<string> ModulesDeclaring(string name) =>
        _modules.TryGetValue(name, out var modules) ? [.. modules] : [];

    public MeantName Meant(string written, string from)
    {
        var (module, name) = QualifiedTypeName.Parse(written);

        if (module is not null)
        {
            return new MeantName(Declares(module, name) ? module : null, name, null);
        }

        if (!_modules.TryGetValue(name, out var modules))
        {
            return new MeantName(null, name, null);
        }

        if (modules.Contains(from))
        {
            return new MeantName(from, name, null);
        }

        return modules.Count == 1
            ? new MeantName(modules.First(), name, null)
            : new MeantName(null, name, [.. modules]);
    }
}
