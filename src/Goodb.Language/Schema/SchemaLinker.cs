using System.Collections.Generic;
using System.Linq;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Records;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Schema.Policies;

namespace Goodb.SourceGeneration.Schema;

/// <summary>
/// Joins the files of a project once each has been read (049): every reference is given the module of its target, each
/// file is given the entities of other files that it reaches, and only then is it held to the rules of a schema.
/// </summary>
internal sealed class SchemaLinker
{
    private readonly DeclarationIndex _index;
    private readonly DeclarationIndex _records;

    private readonly ILookup<
        (string Module, string Name),
        (string File, EntityModel Entity)
    > _declared;

    private readonly Dictionary<string, string?> _moduleSchemas;
    private readonly DeclarationIndex _views;
    private readonly HashSet<string> _computedMembers;

    /// <param name="files">The files of the project, linked or not.</param>
    public SchemaLinker(IReadOnlyList<SchemaModel> files)
    {
        var ordered = files.OrderBy(x => x.FilePath, System.StringComparer.Ordinal).ToList();

        var declarations = ordered
            .SelectMany(
                x => x.Entities,
                (file, entity) => (File: file.FilePath, Module: file.ModuleName, Entity: entity)
            )
            .ToList();

        // A view has its name among those of the entities: that of the module of the writer comes first, whatever it is.
        _index = new DeclarationIndex(
            ordered.SelectMany(
                x => x.Declared,
                (file, declared) => (file.ModuleName, declared.Name)
            )
        );

        _records = new DeclarationIndex(
            ordered.SelectMany(x => x.Records, (file, record) => (file.ModuleName, record.Name))
        );

        _views = new DeclarationIndex(
            ordered.SelectMany(
                x => x.Declared.Where(e => e.IsView),
                (file, view) => (file.ModuleName, view.Name)
            )
        );

        _moduleSchemas = ordered
            .GroupBy(x => x.ModuleName, System.StringComparer.Ordinal)
            .ToDictionary(
                x => x.Key,
                x => x.Select(f => f.ModuleSchema).FirstOrDefault(s => s is not null),
                System.StringComparer.Ordinal
            );

        _computedMembers = ComputedIndexMembers.NamesIn(ordered);

        _declared = declarations.ToLookup(x => (x.Module, x.Entity.Name), x => (x.File, x.Entity));
    }

    /// <summary>Every file of a project, linked to the others and validated.</summary>
    public static IReadOnlyList<SchemaModel> Link(
        IReadOnlyList<SchemaModel> files,
        NamingConvention convention,
        TargetDatabase database = TargetDatabase.Every
    )
    {
        var linker = new SchemaLinker(files);

        return WithoutWhatReachesBrokenFiles(
            WithoutWhatAnotherFileSaysBetter(
                files,
                [.. files.Select(x => linker.Linked(x, convention, database))]
            )
        );
    }

    // What the schema says of a 'by (…)' that the parser refused takes the place of what the parser said, also where a
    // trait of another file wrote it. What the entities of several files find in one trait is said once (#144).
    private static List<SchemaModel> WithoutWhatAnotherFileSaysBetter(
        IReadOnlyList<SchemaModel> files,
        List<SchemaModel> linked
    )
    {
        var saidByTheSchema = new HashSet<LocationInfo>(
            linked.SelectMany(
                (file, i) =>
                    file
                        .Diagnostics.Where(x =>
                            x.Descriptor == DiagnosticDescriptors.InvalidReferenceKeyClause
                            && !files[i].Diagnostics.Contains(x)
                        )
                        .Select(x => x.Location)
                        .OfType<LocationInfo>()
            )
        );

        var told = new HashSet<DiagnosticInfo>();

        var byPath = Enumerable
            .Range(0, linked.Count)
            .OrderBy(i => linked[i].FilePath, System.StringComparer.Ordinal);

        foreach (var i in byPath.ToList())
        {
            var file = linked[i];
            var kept = new List<DiagnosticInfo>();
            var isToldElsewhere = false;

            foreach (var diagnostic in file.Diagnostics)
            {
                // What the parser said gives way to the schema, and what the schema said is told in one file. A session value
                // that a trait of another file reads is of that file (123).
                var isKept =
                    diagnostic.Descriptor == DiagnosticDescriptors.UnknownSessionValue
                        ? diagnostic.Location?.FilePath == file.FilePath
                        : diagnostic.Descriptor != DiagnosticDescriptors.InvalidReferenceKeyClause
                            || (
                                files[i].Diagnostics.Contains(diagnostic)
                                    ? diagnostic.Location is not { } location
                                        || !saidByTheSchema.Contains(location)
                                    : told.Add(diagnostic)
                            );

                if (isKept)
                {
                    kept.Add(diagnostic);
                }
                else
                {
                    isToldElsewhere = true;
                }
            }

            // A file whose error another file says is left unread all the same.
            linked[i] = file with
            {
                Diagnostics = new EquatableArray<DiagnosticInfo>([.. kept]),
                LeavesMembersOut = file.LeavesMembersOut || isToldElsewhere,
            };
        }

        return linked;
    }

    // What is wrong with an entity is reported in its own file. One that reaches it would be lowered against it, so
    // nothing is taken of it either, without saying the same again. That leaves out entities that others reach in turn,
    // so it goes on until a pass leaves nothing more out (#240).
    private static List<SchemaModel> WithoutWhatReachesBrokenFiles(List<SchemaModel> files)
    {
        var left = WithoutWhatReachesDirectly(files);

        return left.Count(x => x.IsValid) == files.Count(x => x.IsValid)
            ? left
            : WithoutWhatReachesBrokenFiles(left);
    }

    private static List<SchemaModel> WithoutWhatReachesDirectly(List<SchemaModel> files)
    {
        var broken = new HashSet<(string?, string)>(
            files.Where(x => !x.IsValid).SelectMany(x => x.Entities).Select(x => (x.Module, x.Name))
        );

        return
        [
            .. files.Select(x =>
                x.IsValid && x.Reached.Any(e => broken.Contains((e.Module, e.Name)))
                    ? x with
                    {
                        LeavesMembersOut = true,
                    }
                    : x
            ),
        ];
    }

    /// <summary>One file, which may be none of those that the linker was made of.</summary>
    public SchemaModel Linked(
        SchemaModel file,
        NamingConvention convention,
        TargetDatabase database = TargetDatabase.Every
    )
    {
        var ambiguities = new List<DiagnosticInfo>();

        var entities = file
            .Entities.Select(x =>
                ComputedIndexMembers.Marked(
                    Resolved(x, file.ModuleName, ambiguities),
                    _computedMembers
                )
            )
            .ToList();

        var records = file.Records.Select(x => Resolved(x, file.ModuleName, ambiguities)).ToList();

        var linked = file with
        {
            Entities = new EquatableArray<EntityModel>([.. entities]),
            Views = new EquatableArray<EntityModel>([
                .. file.Views.Select(x => Resolved(x, file.ModuleName, ambiguities)),
            ]),
            Records = new EquatableArray<RecordModel>([.. records]),
            Reached = new EquatableArray<EntityModel>([.. ReachedBy(entities, records)]),
        };

        return file.Unvalidated is { } pending
            ? Validated(
                linked,
                pending,
                ambiguities,
                convention,
                database,
                x => IsDeclared(x, file.ModuleName),
                x => IsDeclaredRecord(x, file.ModuleName),
                x => IsRecord(x, file.ModuleName),
                x => IsView(x, file.ModuleName),
                x => IsViewTarget(x, file.ModuleName)
            )
            : linked;
    }

    private static SchemaModel Validated(
        SchemaModel file,
        PendingValidation pending,
        IReadOnlyList<DiagnosticInfo> ambiguities,
        NamingConvention convention,
        TargetDatabase database,
        System.Func<string, bool> isEntity,
        System.Func<string, bool> isRecord,
        System.Func<ReferenceModel, bool> isRecordReference,
        System.Func<string, bool> isView,
        System.Func<ReferenceModel, bool> isViewTarget
    )
    {
        var diagnostics = new List<DiagnosticInfo>(file.Diagnostics);
        diagnostics.AddRange(ambiguities.Distinct());

        // Without the members that a broken alias or a refused trait leaves out, the rules would find only what follows from that.
        if (!file.LeavesMembersOut)
        {
            diagnostics.AddRange(
                SchemaValidator.Validate(
                    file.Entities,
                    file.Reached,
                    convention,
                    pending.Traits,
                    file.SeenSessions,
                    database,
                    isEntity,
                    isRecord,
                    isView,
                    isViewTarget
                )
            );

            diagnostics.AddRange(EntityMemberNames.Problems(file.Records, convention));

            diagnostics.AddRange(
                RecordReferenceRules.Problems(
                    file.Records,
                    file.Reachable,
                    pending.Traits,
                    convention,
                    isRecordReference,
                    isViewTarget
                )
            );
        }

        var namesCollide =
            pending.Suggestions.Count > 0
            && (
                file.LeavesMembersOut
                || ColumnNameRules
                    .Problems(
                        file.Entities,
                        ReferenceTargets.Of(file.Reachable),
                        convention,
                        database
                    )
                    .Any()
            );

        var written = RemovedFormSuggestion.Held(diagnostics, pending.Suggestions, namesCollide);

        var refused = new RefusedReferences(ReferenceTargets.Of(file.Reachable), convention);

        return file with
        {
            // What is wrong with a reference is said here, and nothing that follows from it is said of a unit.
            Entities = new EquatableArray<EntityModel>([.. file.Entities.Select(refused.Marked)]),
            Diagnostics = new EquatableArray<DiagnosticInfo>([.. pending.Lexical, .. written]),
            Unvalidated = null,
        };
    }

    // Whether the name, as a file of the module writes it, is that of an entity of the project.
    private bool IsDeclared(string written, string module)
    {
        var meant = _index.Meant(written, module);

        return meant.Module is not null || meant.IsAmbiguous;
    }

    // Whether the name, as a file of the module writes it, means a view.
    private bool IsView(string written, string module)
    {
        var meant = _index.Meant(written, module);

        return meant.Module is { } found && _views.Declares(found, meant.Name);
    }

    // A reference whose module was found is asked about in that one, which need not be the module of the writer.
    private bool IsViewTarget(ReferenceModel reference, string module) =>
        reference.TargetModule is { } found
            ? _views.Declares(found, reference.TargetEntity)
            : IsView(reference.TargetEntity, module);

    // Whether the name, as a file of the module writes it, is that of a record of the project.
    private bool IsDeclaredRecord(string written, string module)
    {
        var meant = _records.Meant(written, module);

        return meant.Module is not null || meant.IsAmbiguous;
    }

    // Whether an unresolved member of a record names another record, of its module or of another (049, 055).
    private bool IsRecord(ReferenceModel reference, string module) =>
        reference.TargetModule is null
        && _records.Meant(reference.TargetEntity, module).Module is not null;

    private RecordModel Resolved(
        RecordModel record,
        string module,
        List<DiagnosticInfo> ambiguities
    )
    {
        var from = record.Module.Length > 0 ? record.Module : module;

        return record with
        {
            References = new EquatableArray<ReferenceModel>([
                .. record.References.Select(x => ResolvedForRecord(x, from, ambiguities)),
            ]),
        };
    }

    // A record of the writer's own module takes precedence over an entity of another module with the same name.
    private ReferenceModel ResolvedForRecord(
        ReferenceModel reference,
        string module,
        List<DiagnosticInfo> ambiguities
    )
    {
        if (reference.IsAmbiguous || reference.TargetModule is not null)
        {
            return reference;
        }

        var written = QualifiedTypeName.Parse(reference.TargetEntity);

        if (
            written.Module is null
            && _records.Declares(module, written.Name)
            && !_index.Declares(module, written.Name)
        )
        {
            return reference;
        }

        return Resolved(reference, module, ambiguities);
    }

    private EntityModel Resolved(
        EntityModel entity,
        string module,
        List<DiagnosticInfo> ambiguities
    )
    {
        var from = entity.Module ?? module;

        return entity with
        {
            Module = from,
            ModuleSchema = _moduleSchemas.TryGetValue(from, out var schema)
                ? schema
                : entity.ModuleSchema,
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x => Resolved(x, from, ambiguities)),
            ]),
        };
    }

    private ReferenceModel Resolved(
        ReferenceModel reference,
        string module,
        List<DiagnosticInfo> ambiguities
    )
    {
        if (reference.IsAmbiguous || reference.TargetModule is not null)
        {
            return reference;
        }

        var meant = _index.Meant(reference.TargetEntity, module);

        if (meant.Module is { } found)
        {
            return reference with { TargetEntity = meant.Name, TargetModule = found };
        }

        if (meant.Candidates is not { } candidates)
        {
            return reference;
        }

        ambiguities.Add(
            AmbiguousName.Told(reference.TargetLocation, reference.Name, meant.Name, candidates)
        );

        // Nothing is reached, and nothing more is said of it.
        return reference with
        {
            IsAmbiguous = true,
        };
    }

    // The entities of other files that the references lead to, and then those that the to-one references of these lead
    // to, which is as far as a key or a shared part is read.
    private IReadOnlyCollection<EntityModel> ReachedBy(
        IReadOnlyList<EntityModel> own,
        IReadOnlyList<RecordModel> records
    )
    {
        var declaredHere = new HashSet<(string?, string)>(own.Select(x => (x.Module, x.Name)));
        var reached = new SortedDictionary<(string Module, string Name), EntityModel>();

        var pending = new Queue<ReferenceModel>(
            own.SelectMany(x => x.References).Concat(records.SelectMany(x => x.References))
        );

        while (pending.Count > 0)
        {
            var reference = pending.Dequeue();

            if (reference.TargetModule is not { } module)
            {
                continue;
            }

            var key = (module, reference.TargetEntity);

            if (declaredHere.Contains(key) || reached.ContainsKey(key) || !_declared.Contains(key))
            {
                continue;
            }

            var first = _declared[key].First();

            var entity = Placeless(Resolved(first.Entity, module, [])) with
            {
                DeclaredIn = first.File,
            };

            reached.Add(key, entity);

            foreach (var further in entity.References.Where(x => x.Kind == ReferenceKind.Ref))
            {
                pending.Enqueue(further);
            }
        }

        return [.. reached.Values];
    }

    // What is reached is not reported on, so it keeps no place: a line that moves in its file changes nothing here.
    private static EntityModel Placeless(EntityModel entity)
    {
        var nowhere = new LocationInfo(string.Empty, default, default);

        return entity with
        {
            // The table of a collection is of its owner's file alone.
            Collections = new([]),
            NameLocation = null,
            Properties = new EquatableArray<PropertyModel>([
                .. entity.Properties.Select(x =>
                    x with
                    {
                        NameLocation = null,
                        Constraints = Placeless(x.Constraints, nowhere),
                        Default = x.Default is { } value ? Placeless(value, nowhere) : null,
                    }
                ),
            ]),
            References = new EquatableArray<ReferenceModel>([
                .. entity.References.Select(x =>
                    x with
                    {
                        TargetLocation = nowhere,
                        NameLocation = null,
                        Order = x.Order is { } order ? order with { Location = nowhere } : null,
                        Index = x.Index is { } index ? index with { Location = nowhere } : null,
                        Start = x.Start is { } start ? start with { Location = nowhere } : null,
                        Key = x.Key is { } key ? key with { Location = nowhere } : null,
                        Owner = x.Owner is { } owner ? owner with { Location = nowhere } : null,
                        KeyParts = new EquatableArray<ReferenceByPart>([
                            .. x.KeyParts.Select(p =>
                                p with
                                {
                                    Location = nowhere,
                                    SharedLocation = null,
                                    RefusedAt = p.RefusedAt is null ? null : nowhere,
                                }
                            ),
                        ]),
                        ByLocation = null,
                        AmbiguousCollectionOptions = new EquatableArray<SharedPart>([
                            .. x.AmbiguousCollectionOptions.Select(p =>
                                p with
                                {
                                    Location = nowhere,
                                }
                            ),
                        ]),
                    }
                ),
            ]),
            Constraints = Placeless(entity.Constraints, nowhere),
            // What refers to a policed entity is warned of by what its policies compare, and reads nothing else of them.
            Policies = new EquatableArray<PolicyModel>([
                .. entity.Policies.Select(x =>
                    x with
                    {
                        Condition = PolicyWarnings.ComparedAlone(x.Condition, nowhere),
                        Location = nowhere,
                    }
                ),
            ]),
        };
    }

    // An insert of another file calls the function too (066), whose arguments are literals.
    private static MemberDefault Placeless(MemberDefault value, LocationInfo nowhere) =>
        value with
        {
            Location = nowhere,
            Call = value.Call is { } call
                ? call with
                {
                    Location = nowhere,
                    Arguments = new EquatableArray<Expression>([
                        .. call.Arguments.Select(x => x with { Location = nowhere }),
                    ]),
                }
                : null,
        };

    // A check is of the table of its entity alone, and its expression keeps places.
    private static EquatableArray<ConstraintModel> Placeless(
        IEnumerable<ConstraintModel> constraints,
        LocationInfo nowhere
    ) =>
        new([
            .. constraints
                .Where(x => x.Kind != ConstraintKind.Check)
                .Select(x =>
                    x with
                    {
                        Location = nowhere,
                        TargetLocations = new EquatableArray<LocationInfo>([]),
                    }
                ),
        ]);
}

/// <summary>What the rules of a schema need of a file that is read and not yet linked.</summary>
/// <param name="Lexical">What is wrong with the characters of the file, which is told first.</param>
/// <param name="Traits">The traits that the module of the file declares.</param>
/// <param name="Suggestions">The declarations that an <c>ORM105</c> writes anew.</param>
internal sealed record PendingValidation(
    EquatableArray<DiagnosticInfo> Lexical,
    EquatableArray<string> Traits,
    EquatableArray<RemovedFormSuggestion> Suggestions
);
