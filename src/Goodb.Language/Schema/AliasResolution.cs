using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A name that another module declares, as an alias may name it (049).</summary>
/// <param name="Qualified">The name with its module.</param>
/// <param name="Kind">What it is, or null for an alias.</param>
/// <param name="Type">What an alias stands for, seen from the module that asks.</param>
internal sealed record ForeignType(string Qualified, DeclaredName? Kind, TypeReference? Type)
{
    /// <summary>The modules that declare it, when several do and the one meant cannot be told.</summary>
    public IReadOnlyList<string>? Candidates { get; init; }

    /// <summary>Whether it is an alias that is broken.</summary>
    public bool IsBroken { get; init; }

    /// <summary>The aliases of the cycle that it is in, each with its module.</summary>
    public IReadOnlyList<string>? Cycle { get; init; }
}

/// <summary>What has a name in a module, of those that a type can be.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Location">Where it is declared; the first place, when several files declare it.</param>
internal sealed record NameHolder(NameKind Kind, LocationInfo Location);

/// <summary>
/// The aliases of one module (035): which names are taken, what each alias comes to, and what is wrong with them, each
/// told once where it is declared.
/// </summary>
internal sealed class AliasResolution
{
    private const string LanguageType = "a type of the language";

    private readonly List<(int File, DiagnosticInfo Problem)> _problems = [];

    // Each name of the module that a type can be, with what it is.
    private readonly Dictionary<string, DeclaredName> _declared = new(
        System.StringComparer.Ordinal
    );

    private readonly Dictionary<string, (int File, int Order, AliasDeclaration Alias)> _aliases =
        new(System.StringComparer.Ordinal);

    private readonly Dictionary<string, TypeReference?> _resolved = new(
        System.StringComparer.Ordinal
    );

    private readonly string _module;

    // The scalars that the files of the module declare with different bases.
    private readonly HashSet<string> _disputed = new(System.StringComparer.Ordinal);

    // What a name means that the module does not declare (049).
    private readonly System.Func<string, ForeignType?> _foreign;

    private AliasResolution(string module, System.Func<string, ForeignType?> foreign)
    {
        _module = module;
        _foreign = foreign;
    }

    /// <summary>The type that each alias of the module names, or null for a broken one.</summary>
    public static IReadOnlyDictionary<string, TypeReference?> TypesOf(
        IReadOnlyList<FileDeclarations> files,
        System.Func<string, ForeignType?> foreign
    )
    {
        var resolution = new AliasResolution(files[0].ModuleName, foreign);
        resolution.ClaimNames(files);
        resolution.ClaimAliases(files);
        resolution.ResolveAll();

        return resolution._resolved;
    }

    /// <param name="files">The files of one module, in the order of their paths.</param>
    /// <param name="foreign">What a name means that the module does not declare.</param>
    public static IEnumerable<FileNames> Of(
        IReadOnlyList<FileDeclarations> files,
        System.Func<string, ForeignType?> foreign
    )
    {
        var resolution = new AliasResolution(files[0].ModuleName, foreign);
        resolution.ClaimNames(files);
        resolution.ClaimAliases(files);
        resolution.ResolveAll();

        var refused = files
            .SelectMany(x => x.Named)
            .Where(x => x.Kind == DeclaredName.Trait)
            .Select(x => x.Name);

        var scalars = resolution.ModuleScalars(files);

        var module = resolution.Module(refused) with
        {
            Scalars = scalars,
            RefusedScalars = resolution.RefusedScalars(files, scalars),
            DisputedScalars = new EquatableArray<string>([
                .. resolution._disputed.OrderBy(x => x, System.StringComparer.Ordinal),
            ]),
            Records = new EquatableArray<string>([
                .. resolution
                    ._declared.Where(x => x.Value == DeclaredName.Record)
                    .Select(x => x.Key)
                    .OrderBy(x => x, System.StringComparer.Ordinal),
            ]),
            Functions = new EquatableArray<string>([
                .. files
                    .SelectMany(x => x.Named)
                    .Where(x => x.Kind == DeclaredName.Function)
                    .Select(x => x.Name)
                    .Distinct()
                    .OrderBy(x => x, System.StringComparer.Ordinal),
            ]),
        };

        // A file is known by its place: two assemblies may give one path.
        return files.Select(
            (x, index) =>
                new FileNames(
                    x.FilePath,
                    module,
                    new EquatableArray<DiagnosticInfo>([
                        .. resolution._problems.Where(p => p.File == index).Select(p => p.Problem),
                    ])
                )
        );
    }

    /// <summary>
    /// What has each name of the module. It is apart from <see cref="Of"/>, whose result has no locations so that a
    /// build reads nothing again when they change.
    /// </summary>
    /// <param name="files">The files of one module, in the order of their paths.</param>
    public static IReadOnlyDictionary<string, NameHolder> HoldersOf(
        IReadOnlyList<FileDeclarations> files
    )
    {
        var resolution = new AliasResolution(string.Empty, _ => null);
        resolution.ClaimNames(files);
        resolution.ClaimAliases(files);
        var holders = new Dictionary<string, NameHolder>(System.StringComparer.Ordinal);

        foreach (var named in files.SelectMany(x => x.Named))
        {
            if (
                !holders.ContainsKey(named.Name)
                && resolution._declared.TryGetValue(named.Name, out var kind)
                && kind == named.Kind
            )
            {
                holders[named.Name] = new NameHolder(KindOf(kind), named.Location);
            }
        }

        foreach (var (name, (_, _, alias)) in resolution._aliases.Select(x => (x.Key, x.Value)))
        {
            holders[name] = new NameHolder(NameKind.Alias, alias.Location);
        }

        return holders;
    }

    private void ResolveAll()
    {
        foreach (var name in _aliases.OrderBy(x => x.Value.Order).Select(x => x.Key).ToList())
        {
            Resolve(name);
        }
    }

    private static NameKind KindOf(DeclaredName kind) =>
        kind switch
        {
            DeclaredName.Entity => NameKind.Entity,
            DeclaredName.Scalar => NameKind.Scalar,
            DeclaredName.Trait => NameKind.Trait,
            DeclaredName.Record => NameKind.Record,
            _ => throw new System.NotSupportedException($"No type has the name of: {kind}"),
        };

    // The scalars as the module has each: several files may declare one, and those with a C# type have to agree (045).
    private EquatableArray<ModuleScalar> ModuleScalars(IReadOnlyList<FileDeclarations> files)
    {
        var scalars = files
            .SelectMany((file, index) => file.Scalars.Select(x => (File: index, Scalar: x)))
            .Where(x => HasItsName(x.Scalar))
            .GroupBy(x => x.Scalar.Name)
            .OrderBy(x => x.Key, System.StringComparer.Ordinal)
            .Select(x => ConvertedScalar(x.Key, x) ?? PlainScalar(files, x.Key, x))
            .OfType<ModuleScalar>();

        return new EquatableArray<ModuleScalar>([.. scalars]);
    }

    // One that is refused its name is nothing: the name keeps meaning the other thing.
    private bool HasItsName(ScalarDeclaration scalar) =>
        _declared.TryGetValue(scalar.Name, out var kind) && kind == DeclaredName.Scalar;

    // A declaration that its file refuses says nothing here.
    private ModuleScalar? ConvertedScalar(
        string name,
        IEnumerable<(int File, ScalarDeclaration Scalar)> declarations
    )
    {
        var sound = declarations
            .Where(x => !x.Scalar.IsCSharpRefused && BaseOf(x.Scalar) is not null)
            .ToList();

        if (
            sound.Select(x => CSharpTypeOf(x.Scalar)).FirstOrDefault(x => x is not null)
            is not { } type
        )
        {
            return null;
        }

        ReportDisagreements(type, sound);

        return new ModuleScalar(name, type.Base, type);
    }

    // Which of two bases is meant cannot be told, so a scalar with both is refused to the units (131).
    private ModuleScalar? PlainScalar(
        IReadOnlyList<FileDeclarations> files,
        string name,
        IEnumerable<(int File, ScalarDeclaration Scalar)> declarations
    )
    {
        var distinctBases = declarations
            .Select(x => (x.File, Base: BaseOf(x.Scalar)))
            .Where(x => x.Base is not null)
            .GroupBy(x => x.Base!)
            .Select(x => (Base: x.Key, x.First().File))
            .ToList();

        if (distinctBases.Count > 1)
        {
            ReportBaseDisagreement(files, name, distinctBases, declarations);

            return null;
        }

        if (declarations.Any(x => x.Scalar.CSharp is not null || x.Scalar.IsCSharpRefused))
        {
            return null;
        }

        return distinctBases is [var only] ? new ModuleScalar(name, only.Base, CSharp: null) : null;
    }

    // Said at every declaration, each base with a file that writes it.
    private void ReportBaseDisagreement(
        IReadOnlyList<FileDeclarations> files,
        string name,
        IReadOnlyList<(string Base, int File)> distinctBases,
        IEnumerable<(int File, ScalarDeclaration Scalar)> declarations
    )
    {
        _disputed.Add(name);

        var described = distinctBases
            .Select(x => $"'{x.Base}' ({System.IO.Path.GetFileName(files[x.File].FilePath)})")
            .ToList();

        var bases =
            $"{string.Join(", ", described.Take(described.Count - 1))} and {described[described.Count - 1]}";

        foreach (var (file, scalar) in declarations)
        {
            Report(
                file,
                DiagnosticDescriptors.ScalarBaseDisagreement,
                scalar.Location,
                name,
                bases
            );
        }
    }

    // One that another file declares well has its type, as the units see it.
    private EquatableArray<string> RefusedScalars(
        IReadOnlyList<FileDeclarations> files,
        EquatableArray<ModuleScalar> scalars
    ) =>
        new([
            .. files
                .SelectMany(x => x.Scalars)
                .Where(x => HasItsName(x) && (x.IsCSharpRefused || BaseOf(x) is null))
                .Select(x => x.Name)
                .Concat(_disputed)
                .Except(scalars.Select(x => x.Name))
                .OrderBy(x => x, System.StringComparer.Ordinal),
        ]);

    private void ReportDisagreements(
        CSharpType type,
        IEnumerable<(int File, ScalarDeclaration Scalar)> declarations
    )
    {
        foreach (
            var (file, scalar) in declarations.Where(x =>
                !CSharpType.AreSame(type, CSharpTypeOf(x.Scalar))
            )
        )
        {
            Report(
                file,
                DiagnosticDescriptors.CSharpTypeDisagreement,
                scalar.Location,
                scalar.Name
            );
        }
    }

    private CSharpType? CSharpTypeOf(ScalarDeclaration scalar) =>
        scalar.CSharp is { } named && BaseOf(scalar) is { } type
            ? new CSharpType(scalar.Name, named.Type, named.Converter, type)
            : null;

    // Null for what no scalar extends: a collection, an alias that is broken, what is no value type.
    private string? BaseOf(ScalarDeclaration scalar)
    {
        var name = ResolvedBaseName(scalar.Base, Local(scalar.Base));

        return name is not null && TypeMap.TryMap(name, out _) ? name : null;
    }

    private string? ResolvedBaseName(string written, string local)
    {
        if (_aliases.ContainsKey(local))
        {
            return _resolved[local] is { IsCollection: false } alias ? alias.Name : null;
        }

        if (!_declared.ContainsKey(local) && _foreign(written) is { } foreign)
        {
            return foreign.Type is { IsCollection: false } foreignAlias ? foreignAlias.Name : null;
        }

        return written;
    }

    private ModuleNames Module(IEnumerable<string> traits) =>
        new(
            new EquatableArray<ModuleAlias>([
                .. _resolved
                    .OrderBy(x => x.Key, System.StringComparer.Ordinal)
                    .Select(x => new ModuleAlias(x.Key, x.Value, IsEntity(x.Value))),
            ]),
            new EquatableArray<string>([
                .. _declared
                    .Where(x => x.Value == DeclaredName.Trait)
                    .Select(x => x.Key)
                    .OrderBy(x => x, System.StringComparer.Ordinal),
            ]),
            new EquatableArray<string>([
                .. traits
                    .Where(x =>
                        !_declared.TryGetValue(x, out var kind) || kind != DeclaredName.Trait
                    )
                    .Distinct()
                    .OrderBy(x => x, System.StringComparer.Ordinal),
            ])
        );

    private bool IsEntity(TypeReference? type) =>
        type is { IsCollection: false }
        && (
            _declared.TryGetValue(type.Name, out var kind)
                ? kind == DeclaredName.Entity
                : _foreign(type.Name) is { Kind: DeclaredName.Entity }
        );

    // An entity and a scalar may be declared by several files of a module, and so may a trait, since each file that
    // extends it declares it. A scalar and a trait are refused a name that something else has. An entity with the name of
    // a value type is reported and keeps the name: its members are read as the value with it or without it.
    private void ClaimNames(IReadOnlyList<FileDeclarations> files)
    {
        foreach (
            var named in files
                .SelectMany(x => x.Named)
                .Where(x => x.Kind is DeclaredName.Entity or DeclaredName.Record)
        )
        {
            _declared[named.Name] = named.Kind;
        }

        RefuseEntitiesNamedAsValueTypes(files);

        foreach (var (file, index) in files.Select((file, index) => (file, index)))
        {
            foreach (var scalar in file.Named.Where(x => x.Kind == DeclaredName.Scalar))
            {
                ClaimScalar(index, scalar);
            }
        }

        foreach (var (file, index) in files.Select((file, index) => (file, index)))
        {
            var ofTheFile = new HashSet<string>(System.StringComparer.Ordinal);

            foreach (var trait in file.Named.Where(x => x.Kind == DeclaredName.Trait))
            {
                var holder =
                    HolderOfTheLanguage(trait.Name)
                    ?? (
                        _declared.TryGetValue(trait.Name, out var kind)
                        && kind != DeclaredName.Trait
                            ? Described(kind)
                            : null
                    )
                    ?? (ofTheFile.Add(trait.Name) ? null : "another trait of this file");

                if (holder is null)
                {
                    _declared[trait.Name] = DeclaredName.Trait;
                }
                else
                {
                    Taken(index, trait.Location, "trait", trait.Name, holder);
                }
            }
        }
    }

    // A member of such a type would be read as the value, never as the entity. A record says the same of itself
    // (ORM413), and the name of a collection type is left to an entity: it is told apart by its '<'.
    private void RefuseEntitiesNamedAsValueTypes(IReadOnlyList<FileDeclarations> files)
    {
        foreach (var (file, index) in files.Select((file, index) => (file, index)))
        {
            foreach (
                var entity in file.Named.Where(x =>
                    x.Kind == DeclaredName.Entity && TypeMap.TryMap(x.Name, out _)
                )
            )
            {
                Taken(index, entity.Location, "entity", entity.Name, LanguageType);
            }
        }
    }

    private void ClaimScalar(int file, NamedDeclaration scalar)
    {
        var holder =
            HolderOfTheLanguage(scalar.Name)
            ?? (
                _declared.TryGetValue(scalar.Name, out var kind) && kind != DeclaredName.Scalar
                    ? Described(kind)
                    : null
            );

        if (holder is null)
        {
            _declared[scalar.Name] = DeclaredName.Scalar;
        }
        else
        {
            Taken(file, scalar.Location, "scalar", scalar.Name, holder);
        }
    }

    private void ClaimAliases(IReadOnlyList<FileDeclarations> files)
    {
        var order = 0;

        foreach (var (file, index) in files.Select((file, index) => (file, index)))
        {
            foreach (var alias in file.Aliases)
            {
                var holder =
                    HolderOfTheLanguage(alias.Name)
                    ?? (_declared.TryGetValue(alias.Name, out var kind) ? Described(kind) : null)
                    ?? (_aliases.ContainsKey(alias.Name) ? "another alias" : null);

                if (holder is null)
                {
                    _aliases[alias.Name] = (index, order++, alias);
                }
                else
                {
                    Taken(index, alias.Location, "alias", alias.Name, holder);
                }
            }
        }
    }

    private static string? HolderOfTheLanguage(string name) =>
        TypeMap.TryMap(name, out _) || CollectionSyntax.KindOf(name) is not null
            ? LanguageType
            : null;

    private static string Described(DeclaredName kind) =>
        kind switch
        {
            DeclaredName.Scalar => "a scalar",
            DeclaredName.Trait => "a trait",
            DeclaredName.Record => "a record",
            _ => "an entity",
        };

    // Without recursion, so that a long chain of aliases cannot overflow the compiler.
    private void Resolve(string name)
    {
        var path = new List<string> { name };
        var onPath = new HashSet<string>(path, System.StringComparer.Ordinal);

        while (path.Count > 0)
        {
            var current = path[path.Count - 1];

            if (_resolved.ContainsKey(current))
            {
                Leave();
                continue;
            }

            var next = NamesOf(_aliases[current].Alias.Type)
                .Select(Local)
                .FirstOrDefault(x => _aliases.ContainsKey(x) && !_resolved.ContainsKey(x));

            if (next is null)
            {
                _resolved[current] = TypeOf(current);
                Leave();
            }
            else if (onPath.Add(next))
            {
                path.Add(next);
            }
            else
            {
                var start = path.IndexOf(next);
                ReportCycle(path.GetRange(start, path.Count - start));
            }
        }

        void Leave()
        {
            onPath.Remove(path[path.Count - 1]);
            path.RemoveAt(path.Count - 1);
        }
    }

    private static IEnumerable<string> NamesOf(TypeReference? type)
    {
        if (type is null)
        {
            yield break;
        }

        if (type.KeyType is { } key)
        {
            yield return key;
        }

        yield return type.Name;
    }

    // Reported at the alias of the cycle that is declared first, and told from there.
    private void ReportCycle(List<string> cycle)
    {
        var first = cycle.OrderBy(x => _aliases[x].Order).First();
        var start = cycle.IndexOf(first);
        var told = cycle.Skip(start).Concat(cycle.Take(start)).Append(first);
        var (file, _, alias) = _aliases[first];

        Report(
            file,
            DiagnosticDescriptors.AliasCycle,
            alias.Location,
            first,
            string.Join(" -> ", told)
        );

        foreach (var name in cycle)
        {
            _resolved[name] = null;
        }
    }

    // Every alias that the type names is resolved by now.
    private TypeReference? TypeOf(string name)
    {
        var (file, _, alias) = _aliases[name];

        // The parser has said why an alias that is not finished names nothing.
        if (alias.Type is not { } type)
        {
            return null;
        }

        if (alias.IsOptional)
        {
            Report(file, DiagnosticDescriptors.OptionalAlias, alias.Location, name);

            return null;
        }

        foreach (var named in NamesOf(type))
        {
            if (!CanBeNamed(named, file, alias))
            {
                return null;
            }
        }

        if (!type.IsCollection)
        {
            // A written size stands after 'String' or 'Decimal', which no alias is.
            return type.Size is null ? Meaning(type.Name) ?? type : type;
        }

        var element = Plain(type.Name, file, alias);
        var key = type.KeyType is { } written ? Plain(written, file, alias) : null;

        return element is null || (type.KeyType is not null && key is null)
            ? null
            : type with
            {
                Name = element,
                KeyType = key,
            };
    }

    // A name of the module as the module says it, and 'module.Name' of another as it is written.
    private string Local(string written) => QualifiedTypeName.Parse(written).SeenFrom(_module);

    // Whether an alias may name it, or false after reporting why not; a broken alias is reported where it is declared.
    private bool CanBeNamed(string named, int file, AliasDeclaration alias)
    {
        var local = Local(named);

        if (_aliases.ContainsKey(local))
        {
            return _resolved[local] is not null;
        }

        var foreign = _declared.ContainsKey(local) ? null : _foreign(local);

        if (foreign is { Candidates: { } modules })
        {
            Report(
                file,
                DiagnosticDescriptors.AmbiguousEntity,
                alias.Location,
                alias.Name,
                local,
                string.Join(", ", modules),
                QualifiedTypeName.Join(modules[0], local)
            );

            return false;
        }

        var kind =
            foreign?.Kind
            ?? (_declared.TryGetValue(local, out var own) ? own : (DeclaredName?)null);

        if (kind == DeclaredName.Trait)
        {
            Report(
                file,
                DiagnosticDescriptors.TraitAsType,
                alias.Location,
                $"Alias '{alias.Name}' cannot name",
                named
            );

            return false;
        }

        if (foreign is { IsBroken: true })
        {
            ReportCycleAcrossModules(foreign, file, alias);

            return false;
        }

        if (kind is null && foreign is null && !TypeMap.TryMap(local, out _))
        {
            Report(
                file,
                DiagnosticDescriptors.UnknownAliasedType,
                alias.Location,
                alias.Name,
                named
            );

            return false;
        }

        return true;
    }

    // Told at each alias that names another module and is named back by it.
    private void ReportCycleAcrossModules(ForeignType named, int file, AliasDeclaration alias)
    {
        var told = QualifiedTypeName.Join(_module, alias.Name);

        if (named.Cycle is { } cycle && cycle.Contains(told))
        {
            Report(
                file,
                DiagnosticDescriptors.AliasCycle,
                alias.Location,
                alias.Name,
                string.Join(
                    " -> ",
                    [
                        told,
                        named.Qualified,
                        .. cycle.Where(x => x != named.Qualified && x != told),
                        told,
                    ]
                )
            );
        }
    }

    // What a name stands for when it is an alias, or what an alias says of one of another module; null for a name that is
    // the type itself.
    private TypeReference? Meaning(string written)
    {
        var local = Local(written);

        if (_aliases.ContainsKey(local))
        {
            return _resolved[local];
        }

        if (_declared.ContainsKey(local) || _foreign(local) is not { } foreign)
        {
            return local == written ? null : new TypeReference(local);
        }

        return foreign.Type ?? new TypeReference(foreign.Qualified);
    }

    // The name of a type inside of a collection, which takes no collection.
    private string? Plain(string name, int file, AliasDeclaration alias)
    {
        if (Meaning(name) is not { } type)
        {
            return name;
        }

        if (!type.IsCollection && type.Size is null)
        {
            return type.Name;
        }

        if (!type.IsCollection)
        {
            Report(
                file,
                DiagnosticDescriptors.MisplacedTypeSize,
                alias.Location,
                $"The alias '{name}'",
                "a value of a collection has no column of its own"
            );

            return null;
        }

        Report(
            file,
            DiagnosticDescriptors.SyntaxError,
            alias.Location,
            $"'{name}' is a collection, and a collection takes none"
        );

        return null;
    }

    private void Taken(int file, LocationInfo location, string what, string name, string holder) =>
        Report(file, DiagnosticDescriptors.TakenTypeName, location, what, name, holder);

    private void Report(
        int file,
        DiagnosticDescriptor descriptor,
        LocationInfo location,
        params string[] args
    ) =>
        _problems.Add(
            (file, new DiagnosticInfo(descriptor, location, new EquatableArray<string>(args)))
        );
}
