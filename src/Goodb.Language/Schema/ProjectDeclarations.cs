using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Types;

namespace Goodb.SourceGeneration.Schema;

/// <summary>A file as the declarations that others take from it are read.</summary>
internal sealed record DeclaringFile(
    string Path,
    string Text,
    FileDeclarations Declarations,
    FileNames Names
);

/// <summary>A scalar of a module.</summary>
internal sealed record SharedScalar(string Module, ScalarTypeModel Scalar);

/// <summary>A declaration of members that another one extends.</summary>
internal sealed record SharedEntity(string Module, EntityModel Entity);

/// <summary>
/// What the files of a project declare that other files may take: the scalars, what some declaration extends (049),
/// and the records (055). Equatable for pipeline caching.
/// </summary>
internal sealed record ProjectDeclarations(
    EquatableArray<SharedScalar> Scalars,
    EquatableArray<SharedEntity> Entities,
    EquatableArray<ModuleDeclaration> Declared
)
{
    // Indexed from Declared, Scalars, and Entities once per instance; the copy constructor clears it so 'with' copies rebuild.
    private NameResolution? _resolution;

    private ProjectDeclarations(ProjectDeclarations original)
    {
        Scalars = original.Scalars;
        Entities = original.Entities;
        Declared = original.Declared;
        Records = original.Records;
    }

    /// <summary>The records of every file, each with its module.</summary>
    public EquatableArray<RecordModel> Records { get; init; } = new([]);

    private NameResolution Resolution
    {
        get
        {
            if (Volatile.Read(ref _resolution) is { } existing)
            {
                return existing;
            }

            var index = Index();
            var byName = Declared.ToLookup(x => (x.Module, x.Name));
            var firstScalars = new Dictionary<(string Module, string Name), ScalarTypeModel>();

            foreach (var scalar in Scalars)
            {
                if (!firstScalars.ContainsKey((scalar.Module, scalar.Scalar.Name)))
                {
                    firstScalars[(scalar.Module, scalar.Scalar.Name)] = scalar.Scalar;
                }
            }

            var firstEntities = new Dictionary<(string Module, string Name), EntityModel>();

            foreach (var entity in Entities)
            {
                if (!firstEntities.ContainsKey((entity.Module, entity.Entity.Name)))
                {
                    firstEntities[(entity.Module, entity.Entity.Name)] = entity.Entity;
                }
            }

            var built = new NameResolution(
                index,
                Circular(index),
                byName,
                firstScalars,
                firstEntities
            );

            return Interlocked.CompareExchange(ref _resolution, built, null) ?? built;
        }
    }

    /// <summary>What the parser of <paramref name="file"/> takes from the other files.</summary>
    public FileImports ImportsOf(FileDeclarations file, ModuleNames names)
    {
        var taken = new TakenDeclarations();

        var own = new HashSet<string>(
            file.Named.Select(x => x.Name),
            System.StringComparer.Ordinal
        );

        var mentioned = new HashSet<string>(file.Mentions, System.StringComparer.Ordinal);

        // An alias names a type that the file does not write.
        var mentions = file
            .Mentions.Concat(
                names.Aliases.Where(x => mentioned.Contains(x.Name)).SelectMany(Targets)
            )
            .Distinct();

        foreach (var written in mentions.Where(x => !own.Contains(x)))
        {
            Take(written, file.ModuleName, taken);
        }

        return new FileImports(
            new EquatableArray<ImportedScalar>([.. taken.Scalars]),
            new EquatableArray<ImportedEntity>([.. taken.Entities]),
            new EquatableArray<ImportedAmbiguity>([.. taken.Ambiguous]),
            new EquatableArray<string>([.. taken.Circular])
        );
    }

    public bool Equals(ProjectDeclarations? other) =>
        other is not null
        && Scalars.Equals(other.Scalars)
        && Entities.Equals(other.Entities)
        && Declared.Equals(other.Declared)
        && Records.Equals(other.Records);

    public override int GetHashCode() =>
        (Scalars.GetHashCode() * 397)
        ^ (Entities.GetHashCode() * 31)
        ^ (Declared.GetHashCode() * 17)
        ^ Records.GetHashCode();

    /// <summary>The names of a file with the records that it may write (055).</summary>
    public FileNames NamesOf(FileNames names) => ProjectNames.WithRecords(names, Records);

    // What one name that a file writes brings to it.
    private void Take(string written, string from, TakenDeclarations taken)
    {
        var meant = Resolution.Index.Meant(written, from);

        if (meant.Candidates is { } modules)
        {
            taken.Ambiguous.Add(
                new ImportedAmbiguity(written, new EquatableArray<string>([.. modules]))
            );

            return;
        }

        if (meant.Module is not { } module)
        {
            return;
        }

        if (Resolution.Circular.Contains(QualifiedTypeName.Join(module, meant.Name)))
        {
            taken.Circular.Add(written);

            return;
        }

        if (Single(module, meant.Name) is not { } declaration)
        {
            // Files of one module that declare the name differently.
            taken.Ambiguous.Add(
                new ImportedAmbiguity(written, new EquatableArray<string>([module]))
                {
                    RefusesMembers = Resolution
                        .ByName[(module, meant.Name)]
                        .All(x => x.Kind == DeclaredName.Scalar),
                }
            );

            return;
        }

        if (declaration.Kind == DeclaredName.Scalar)
        {
            if (Resolution.FirstScalars.TryGetValue((module, meant.Name), out var scalar))
            {
                taken.Scalars.Add(new ImportedScalar(written, scalar));
            }

            return;
        }

        if (Resolution.FirstEntities.TryGetValue((module, meant.Name), out var entity))
        {
            taken.Entities.Add(new ImportedEntity(written, SeenFrom(entity, from)));
        }
    }

    /// <summary>Reads what other files may take, each declaration after what it extends.</summary>
    public static ProjectDeclarations Of(IReadOnlyList<DeclaringFile> files)
    {
        var ordered = files.OrderBy(x => x.Path, System.StringComparer.Ordinal).ToList();

        // A scalar that is refused its name (ORM323) is nothing: elsewhere too, the name keeps meaning the other thing.
        var holders = ProjectNames.HoldersByModule(ordered.Select(x => x.Declarations));

        var project = new ProjectDeclarations(
            new EquatableArray<SharedScalar>([.. SharedScalarsOf(ordered, holders)]),
            new EquatableArray<SharedEntity>([]),
            new EquatableArray<ModuleDeclaration>([.. DeclaredBy(ordered, holders)])
        );

        project = project with
        {
            Records = new EquatableArray<RecordModel>([.. RecordsOf(project, ordered)]),
        };

        return WithTemplates(
            project,
            [.. ordered.Select(x => x with { Names = project.NamesOf(x.Names) })]
        );
    }

    // A record serves every file of its module, so the records are read before any schema is. What is wrong with them
    // is said when the file is read.
    private static IEnumerable<RecordModel> RecordsOf(
        ProjectDeclarations project,
        IReadOnlyList<DeclaringFile> files
    ) =>
        files
            .Where(x => x.Declarations.Named.Any(n => n.Kind == DeclaredName.Record))
            .SelectMany(x => Parsed(x, project.ImportsOf(x.Declarations, x.Names.Module)).Records);

    private static IEnumerable<ModuleDeclaration> DeclaredBy(
        IReadOnlyList<DeclaringFile> files,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, NameHolder>> holders
    )
    {
        // Which of two bases is meant is said at the declarations (131), and not again where the scalar is used.
        var disputed = new HashSet<(string Module, string Name)>(
            files.SelectMany(x =>
                x.Names.Module.DisputedScalars.Select(n => (x.Declarations.ModuleName, n))
            )
        );

        var named = files.SelectMany(
            x =>
                x.Declarations.Named.Where(n =>
                    n.Kind != DeclaredName.Function
                    && (
                        n.Kind != DeclaredName.Scalar
                        || IsScalar(holders, x.Declarations.ModuleName, n.Name)
                    )
                ),
            (file, declared) =>
                new ModuleDeclaration(
                    file.Declarations.ModuleName,
                    declared.Name,
                    declared.Kind,
                    declared.Shape ?? string.Empty,
                    declared.Extends
                )
                {
                    IsDisputed = disputed.Contains((file.Declarations.ModuleName, declared.Name)),
                }
        );

        var aliases = files.SelectMany(
            x => x.Declarations.Aliases,
            (file, alias) =>
                new ModuleDeclaration(
                    file.Declarations.ModuleName,
                    alias.Name,
                    null,
                    string.Empty,
                    new EquatableArray<string>([])
                )
        );

        return named.Concat(aliases);
    }

    private static IEnumerable<SharedScalar> SharedScalarsOf(
        IReadOnlyList<DeclaringFile> files,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, NameHolder>> holders
    ) =>
        files
            .Where(x => x.Declarations.Named.Any(n => n.Kind == DeclaredName.Scalar))
            .SelectMany(x =>
                Parsed(x, FileImports.None)
                    .Scalars.Where(s => IsScalar(holders, x.Declarations.ModuleName, s.Name))
                    .Select(s => new SharedScalar(x.Declarations.ModuleName, s))
            );

    // Each turn reads what extends what the turn before it read; a chain is no longer than the files.
    private static ProjectDeclarations WithTemplates(
        ProjectDeclarations project,
        IReadOnlyList<DeclaringFile> files
    )
    {
        var extended = new HashSet<string>(
            project
                .Declared.SelectMany(x => x.Extends)
                .Select(x => QualifiedTypeName.Parse(x).Name),
            System.StringComparer.Ordinal
        );

        var declaring = files
            .Where(x => x.Declarations.Named.Any(n => extended.Contains(n.Name)))
            .ToList();

        var index = project.Index();

        for (var turn = 0; turn <= declaring.Count; turn++)
        {
            var read = new EquatableArray<SharedEntity>([
                .. declaring.SelectMany(x =>
                    Parsed(x, project.ImportsOf(x.Declarations, x.Names.Module))
                        .Entities.Where(e => extended.Contains(e.Name))
                        .Select(e => new SharedEntity(
                            x.Declarations.ModuleName,
                            Qualified(e, x.Declarations.ModuleName, index)
                        ))
                ),
            ]);

            if (read.Equals(project.Entities))
            {
                break;
            }

            project = project with { Entities = read };
        }

        return project;
    }

    private static bool IsScalar(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, NameHolder>> holders,
        string module,
        string name
    ) => holders[module].TryGetValue(name, out var holder) && holder.Kind == NameKind.Scalar;

    private static ParseResult Parsed(DeclaringFile file, FileImports imports) =>
        SchemaParser.Parse(
            file.Path,
            file.Text,
            file.Names.Module,
            SchemaValidator.Takes,
            SchemaValidator.TakesOverEntity,
            imports: imports
        );

    private DeclarationIndex Index() => new(Declared.Select(x => (x.Module, x.Name)));

    // The declaration that stands for a name of a module, or null when its files declare it differently.
    private ModuleDeclaration? Single(string module, string name)
    {
        var declarations = Resolution.ByName[(module, name)].ToList();

        // A scalar with two bases is told where it is declared (131), so what writes it is not told anything more.
        return
            declarations.All(x => x.IsDisputed)
            || declarations.Select(x => x.Shape).Distinct().Count() == 1
            ? declarations[0]
            : null;
    }

    // Those that extend themselves through more than what stands before them in their own file.
    private HashSet<string> Circular(DeclarationIndex index)
    {
        var bases = Declared
            .Where(x => x.Extends.Count > 0)
            .SelectMany(
                x =>
                    x.Extends.Select(e => index.Meant(e, x.Module))
                        .Where(m => m.Module is not null),
                (x, meant) => (From: QualifiedTypeName.Join(x.Module, x.Name), To: meant.Qualified)
            )
            .ToLookup(x => x.From, x => x.To, System.StringComparer.Ordinal);

        return new HashSet<string>(
            bases.Select(x => x.Key).Where(x => Reaches(x, x)),
            System.StringComparer.Ordinal
        );

        bool Reaches(string from, string wanted)
        {
            var pending = new Queue<string>(bases[from]);
            var seen = new HashSet<string>(System.StringComparer.Ordinal);

            while (pending.Count > 0)
            {
                var next = pending.Dequeue();

                if (next == wanted)
                {
                    return true;
                }

                if (seen.Add(next))
                {
                    foreach (var further in bases[next])
                    {
                        pending.Enqueue(further);
                    }
                }
            }

            return false;
        }
    }

    private static IEnumerable<string> Targets(ModuleAlias alias) =>
        alias.Type is not { } type ? []
        : type.KeyType is { } key ? [key, type.Name]
        : [type.Name];

    // The references of what is extended mean what they meant where they are written.
    private static EntityModel Qualified(
        EntityModel entity,
        string module,
        DeclarationIndex index
    ) =>
        entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    index.Meant(x.TargetEntity, module) is { Module: not null } meant
                        ? x with
                        {
                            TargetEntity = meant.Qualified,
                        }
                        : x
                ),
            ]),
        };

    private static EntityModel SeenFrom(EntityModel entity, string module) =>
        entity with
        {
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    x with
                    {
                        TargetEntity = QualifiedTypeName.Parse(x.TargetEntity).SeenFrom(module),
                    }
                ),
            ]),
        };
}

/// <summary>A declaration of a name, as the others need to know of it.</summary>
/// <param name="Module">Its module.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind">What it is, or null for an alias.</param>
/// <param name="Shape">What it says, token by token.</param>
/// <param name="Extends">What it extends, as written.</param>
internal sealed record ModuleDeclaration(
    string Module,
    string Name,
    DeclaredName? Kind,
    string Shape,
    EquatableArray<string> Extends
)
{
    /// <summary>Whether it is a scalar that its module declares with two bases (131).</summary>
    public bool IsDisputed { get; init; }
}

/// <summary>Which declaration each name means, and which of them extend themselves.</summary>
internal sealed record NameResolution(
    DeclarationIndex Index,
    HashSet<string> Circular,
    ILookup<(string Module, string Name), ModuleDeclaration> ByName,
    IReadOnlyDictionary<(string Module, string Name), ScalarTypeModel> FirstScalars,
    IReadOnlyDictionary<(string Module, string Name), EntityModel> FirstEntities
);

/// <summary>What the names of one file bring to it, gathered one by one.</summary>
internal sealed class TakenDeclarations
{
    public List<ImportedScalar> Scalars { get; } = [];

    public List<ImportedEntity> Entities { get; } = [];

    public List<ImportedAmbiguity> Ambiguous { get; } = [];

    public List<string> Circular { get; } = [];
}
