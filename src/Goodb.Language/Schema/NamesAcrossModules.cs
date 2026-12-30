using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// What the names of one module mean to the others (049): the aliases, traits and functions that a file may write, of its
/// module or of another one.
/// </summary>
internal sealed class NamesAcrossModules
{
    private readonly Dictionary<(string Module, string Name), DeclaredName> _kinds = new();
    private readonly Dictionary<string, IReadOnlyDictionary<string, TypeReference?>> _aliases = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<string, IReadOnlyList<string>> _cycles = new(
        System.StringComparer.Ordinal
    );

    private readonly DeclarationIndex _types;
    private readonly DeclarationIndex _functions;
    private readonly EquatableArray<string> _modules;

    private NamesAcrossModules(IReadOnlyList<FileDeclarations> files)
    {
        var named = files
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .SelectMany(x => x.Named, (file, declared) => (file.ModuleName, declared))
            .ToList();

        foreach (var (module, declared) in named)
        {
            if (declared.Kind != DeclaredName.Function)
            {
                _kinds[(module, declared.Name)] = declared.Kind;
            }
        }

        var aliases = files.SelectMany(
            x => x.Aliases,
            (file, alias) => (file.ModuleName, alias.Name)
        );

        _types = new DeclarationIndex(_kinds.Keys.Concat(aliases));

        _functions = new DeclarationIndex(
            named
                .Where(x => x.declared.Kind == DeclaredName.Function)
                .Select(x => (x.ModuleName, x.declared.Name))
        );

        _modules = new EquatableArray<string>([
            .. files
                .Select(x => x.ModuleName)
                .Distinct()
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ]);
    }

    /// <summary>What a name means that <paramref name="module"/> does not declare itself.</summary>
    public System.Func<string, ForeignType?> SeenFrom(string module) =>
        written => Foreign(written, module);

    /// <summary>The names of a file with those of other modules that it writes.</summary>
    public FileNames AddedTo(FileNames names, FileDeclarations file)
    {
        var module = file.ModuleName;
        var aliases = names.Module.Aliases.ToList();
        var traits = names.Module.Traits.ToList();
        var functions = names.Module.Functions.ToList();

        foreach (var written in file.Mentions)
        {
            if (FunctionWrittenAs(written, module) is { } function)
            {
                functions.Add(function);
            }

            if (TypeWrittenAs(written, module) is not { } meant)
            {
                continue;
            }

            if (
                _aliases.TryGetValue(meant.Module!, out var declared)
                && declared.ContainsKey(meant.Name)
            )
            {
                var type = SeenFrom(declared[meant.Name], meant.Module!, module);
                aliases.Add(new ModuleAlias(written, type, IsEntity(type, module)));
            }
            else if (
                _kinds.TryGetValue((meant.Module!, meant.Name), out var kind)
                && kind == DeclaredName.Trait
            )
            {
                traits.Add(written);
            }
        }

        return names with
        {
            Module = names.Module with
            {
                Aliases = new EquatableArray<ModuleAlias>([.. aliases]),
                Traits = new EquatableArray<string>([.. traits]),
                Functions = new EquatableArray<string>([.. functions]),
                Modules = _modules,
            },
        };
    }

    /// <summary>
    /// The names of a file with the scalars of other modules that it writes, which a unit and a session value may be
    /// typed by as by one of the module (045).
    /// </summary>
    /// <param name="names">The names of the file, with those that <see cref="AddedTo"/> gave it.</param>
    /// <param name="file">The declarations of the file.</param>
    /// <param name="modules">What each module has of its own.</param>
    public FileNames ScalarsAddedTo(
        FileNames names,
        FileDeclarations file,
        IReadOnlyDictionary<string, ModuleNames> modules
    )
    {
        var from = file.ModuleName;
        var scalars = names.Module.Scalars.ToList();
        var refused = names.Module.RefusedScalars.ToList();
        var records = names.Module.Records.ToList();
        var disputed = names.Module.DisputedScalars.ToList();

        var mentions = new HashSet<string>(file.Mentions, System.StringComparer.Ordinal);

        // An alias names a type that the file does not write.
        var written = file.Mentions.Concat(
            names
                .Module.Aliases.Where(x => x.Type is not null && mentions.Contains(x.Name))
                .SelectMany(x => NamesOf(x.Type!))
        );

        var ambiguous = new List<ImportedAmbiguity>();

        foreach (var name in written.Distinct())
        {
            if (AmbiguousType(name, from) is { } candidates)
            {
                ambiguous.Add(
                    new ImportedAmbiguity(name, new EquatableArray<string>([.. candidates]))
                );
            }

            if (
                TypeWrittenAs(name, from) is not { } meant
                || !_kinds.TryGetValue((meant.Module!, meant.Name), out var kind)
            )
            {
                continue;
            }

            // A record is a parameter of a unit that writes what an entity inherited from another module (048).
            if (kind == DeclaredName.Record)
            {
                records.Add(name);

                continue;
            }

            if (
                kind != DeclaredName.Scalar
                || !modules.TryGetValue(meant.Module!, out var declaring)
            )
            {
                continue;
            }

            if (declaring.ScalarNamed(meant.Name) is { } scalar)
            {
                scalars.Add(scalar with { Name = name });
            }
            else if (declaring.RefusedScalars.Contains(meant.Name))
            {
                refused.Add(name);

                if (declaring.DisputedScalars.Contains(meant.Name))
                {
                    disputed.Add(name);
                }
            }
        }

        return names with
        {
            Module = names.Module with
            {
                Scalars = new EquatableArray<ModuleScalar>([.. scalars]),
                RefusedScalars = new EquatableArray<string>([.. refused]),
                Records = new EquatableArray<string>([.. records]),
                DisputedScalars = new EquatableArray<string>([.. disputed]),
                AmbiguousTypes = new EquatableArray<ImportedAmbiguity>([.. ambiguous]),
            },
        };
    }

    // The modules whose scalars or aliases the name may mean, when several declare it and the module of the file none.
    private IReadOnlyList<string>? AmbiguousType(string name, string from) =>
        _types.Meant(name, from) is { Candidates: { } modules }
        && modules.All(x => IsValueType(x, name))
            ? modules
            : null;

    private bool IsValueType(string module, string name) =>
        _kinds.TryGetValue((module, name), out var kind)
            && kind is DeclaredName.Scalar or DeclaredName.Record
        || _aliases.TryGetValue(module, out var declared) && declared.ContainsKey(name);

    public static NamesAcrossModules Of(IReadOnlyList<FileDeclarations> files)
    {
        var names = new NamesAcrossModules(files);
        names.ResolveAliases(files);

        return names;
    }

    // An alias may name that of another module: each turn resolves those that name what the turn before it resolved,
    // until a turn changes nothing.
    private void ResolveAliases(IReadOnlyList<FileDeclarations> files)
    {
        var modules = files
            .OrderBy(x => x.FilePath, System.StringComparer.Ordinal)
            .GroupBy(x => x.ModuleName)
            .Where(x => x.Any(f => f.Aliases.Count > 0))
            .Select(x => (Module: x.Key, Files: x.ToList()))
            .ToList();

        if (modules.Count == 0)
        {
            return;
        }

        if (modules.Count == 1)
        {
            var (module, ofModule) = modules[0];
            _aliases[module] = AliasResolution.TypesOf(ofModule, SeenFrom(module));

            return;
        }

        FindCycles(files);
        var turns = files.Sum(x => x.Aliases.Count);

        for (var turn = 0; turn <= turns; turn++)
        {
            var isSettled = true;

            foreach (var (module, ofModule) in modules)
            {
                var resolved = AliasResolution.TypesOf(ofModule, SeenFrom(module));
                isSettled &= _aliases.TryGetValue(module, out var before) && Same(before, resolved);
                _aliases[module] = resolved;
            }

            if (isSettled)
            {
                return;
            }
        }
    }

    // The aliases that lead back to themselves through another module; one within a module is its resolution's to say.
    private void FindCycles(IReadOnlyList<FileDeclarations> files)
    {
        var named = files
            .SelectMany(x => x.Aliases, (file, alias) => (Module: file.ModuleName, Alias: alias))
            .Where(x => x.Alias.Type is not null)
            .SelectMany(
                x => NamesOf(x.Alias.Type!),
                (x, written) =>
                    (
                        From: QualifiedTypeName.Join(x.Module, x.Alias.Name),
                        To: _types.Meant(written, x.Module)
                    )
            )
            .Where(x => x.To.Module is not null)
            .ToLookup(x => x.From, x => x.To.Qualified, System.StringComparer.Ordinal);

        foreach (var component in StrongComponents(named))
        {
            if (
                component.Count <= 1
                || component.Select(x => QualifiedTypeName.Parse(x).Module).Distinct().Count() <= 1
            )
            {
                continue;
            }

            var members = new HashSet<string>(component, System.StringComparer.Ordinal);

            foreach (var alias in component)
            {
                _cycles[alias] = ReachedIn(named, alias, members);
            }
        }
    }

    private static IEnumerable<string> NamesOf(TypeReference type) =>
        type.KeyType is { } key ? [key, type.Name] : [type.Name];

    private static bool Same(
        IReadOnlyDictionary<string, TypeReference?> before,
        IReadOnlyDictionary<string, TypeReference?> after
    ) =>
        before.Count == after.Count
        && before.All(x => after.TryGetValue(x.Key, out var type) && Equals(type, x.Value));

    private ForeignType? Foreign(string written, string from)
    {
        var meant = _types.Meant(written, from);

        if (meant.IsAmbiguous)
        {
            return new ForeignType(written, null, null) { Candidates = meant.Candidates };
        }

        if (meant.Module is null || meant.Module == from)
        {
            return null;
        }

        if (_kinds.TryGetValue((meant.Module, meant.Name), out var kind))
        {
            return new ForeignType(meant.Qualified, kind, null);
        }

        // An alias that is not resolved yet, or that is broken.
        if (
            !_aliases.TryGetValue(meant.Module, out var declared)
            || !declared.TryGetValue(meant.Name, out var type)
            || type is null
        )
        {
            return new ForeignType(meant.Qualified, null, null)
            {
                IsBroken = true,
                Cycle = _cycles.TryGetValue(meant.Qualified, out var cycle) ? cycle : null,
            };
        }

        return new ForeignType(meant.Qualified, null, SeenFrom(type, meant.Module, from));
    }

    // The declaration that the module means by the name, when a file of it would not find it among its own names.
    private MeantName? TypeWrittenAs(string written, string from)
    {
        var meant = _types.Meant(written, from);
        var isOwn = meant.Module == from && meant.Name == written;

        return meant.Module is null || isOwn ? null : meant;
    }

    // 'module.name' of a function, of this module or of another (049).
    private string? FunctionWrittenAs(string written, string from)
    {
        var (module, name) = QualifiedTypeName.Parse(written);

        return module is not null && _functions.Declares(module, name) ? written : null;
    }

    // What an alias of 'source' names, as 'consumer' says it.
    private TypeReference? SeenFrom(TypeReference? type, string source, string consumer)
    {
        if (type is null || source == consumer)
        {
            return type;
        }

        return type with
        {
            Name = Said(type.Name, source, consumer),
            KeyType = type.KeyType is { } key ? Said(key, source, consumer) : null,
        };
    }

    private string Said(string written, string source, string consumer)
    {
        var (module, name) = QualifiedTypeName.Parse(written);

        if (module is null && (TypeMap.TryMap(name, out _) || !_types.Declares(source, name)))
        {
            return written;
        }

        return QualifiedTypeName.Of(module ?? source, name).SeenFrom(consumer);
    }

    private bool IsEntity(TypeReference? type, string from)
    {
        if (type is not { IsCollection: false })
        {
            return false;
        }

        var meant = _types.Meant(type.Name, from);

        return meant.Module is not null
            && _kinds.TryGetValue((meant.Module, meant.Name), out var kind)
            && kind == DeclaredName.Entity;
    }

    // Iterative Tarjan's SCC: O(V + E) and safe on deep alias chains without recursion.
    private static List<List<string>> StrongComponents(ILookup<string, string> edges)
    {
        var components = new List<List<string>>();
        var nextIndex = 0;
        var indices = new Dictionary<string, int>(System.StringComparer.Ordinal);
        var lowLink = new Dictionary<string, int>(System.StringComparer.Ordinal);
        var onStack = new HashSet<string>(System.StringComparer.Ordinal);
        var stack = new Stack<string>();
        var frames = new Stack<(string Node, IEnumerator<string> Neighbors)>();

        foreach (var start in edges.Select(x => x.Key))
        {
            if (!indices.ContainsKey(start))
            {
                VisitFrom(start);
            }
        }

        return components;

        void VisitFrom(string start)
        {
            Enter(start);

            while (frames.Count > 0)
            {
                var (node, neighbors) = frames.Peek();

                if (neighbors.MoveNext())
                {
                    var next = neighbors.Current;

                    if (!indices.TryGetValue(next, out var seenIndex))
                    {
                        Enter(next);
                    }
                    else if (onStack.Contains(next))
                    {
                        lowLink[node] = System.Math.Min(lowLink[node], seenIndex);
                    }

                    continue;
                }

                Leave(node, neighbors);
            }
        }

        void Enter(string node)
        {
            indices[node] = lowLink[node] = nextIndex++;
            stack.Push(node);
            onStack.Add(node);
            frames.Push((node, edges[node].GetEnumerator()));
        }

        void Leave(string node, IEnumerator<string> neighbors)
        {
            neighbors.Dispose();
            frames.Pop();

            if (frames.Count > 0)
            {
                var parent = frames.Peek().Node;
                lowLink[parent] = System.Math.Min(lowLink[parent], lowLink[node]);
            }

            if (lowLink[node] == indices[node])
            {
                components.Add(PopComponent(node));
            }
        }

        List<string> PopComponent(string root)
        {
            var component = new List<string>();

            while (true)
            {
                var member = stack.Pop();
                onStack.Remove(member);
                component.Add(member);

                if (member == root)
                {
                    return component;
                }
            }
        }
    }

    private static List<string> ReachedIn(
        ILookup<string, string> edges,
        string from,
        HashSet<string> members
    )
    {
        var reached = new List<string>(members.Count);
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        var pending = new Queue<string>(edges[from].Where(members.Contains));

        while (pending.Count > 0)
        {
            var next = pending.Dequeue();

            if (!seen.Add(next))
            {
                continue;
            }

            reached.Add(next);

            foreach (var further in edges[next].Where(members.Contains))
            {
                pending.Enqueue(further);
            }
        }

        return reached;
    }
}
