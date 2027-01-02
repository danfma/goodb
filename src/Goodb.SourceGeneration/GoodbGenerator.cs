using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Groups;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Types;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Reporting;
using Goodb.SourceGeneration.Schema;
using Goodb.SourceGeneration.Schema.Policies;
using Goodb.SourceGeneration.Views;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration;

/// <summary>
/// Incremental source generator for the GoodbQL DSL. Rooted at <c>AdditionalTextsProvider</c> so it
/// only runs when GoodbQL files change (research §5). A unified <c>.goql</c> file carries both the
/// schema (entities/scalars) and its units (queries/mutations) for one module; entities compile into
/// strongly-typed partial types in a .NET-friendly namespace (FR-046) and units into ISession methods.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class GoodbGenerator : IIncrementalGenerator
{
    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var goqlTexts = context.AdditionalTextsProvider.Where(static text =>
            text.Path.EndsWith(ProjectCheck.Extension, StringComparison.Ordinal)
        );

        // The Link of each file that has one, which says where a file from outside of the project folder belongs.
        var links = context
            .AdditionalTextsProvider.Where(static text =>
                text.Path.EndsWith(ProjectCheck.Extension, StringComparison.Ordinal)
                || MigrationDirectoryFile.IsOne(text.Path)
            )
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(
                static (pair, _) =>
                    pair
                        .Right.GetOptions(pair.Left)
                        .TryGetValue("build_metadata.AdditionalFiles.Link", out var link)
                        ? new FileLink(pair.Left.Path, link)
                        : new FileLink(pair.Left.Path, string.Empty)
            )
            .Where(static x => x.Link.Length > 0)
            .Collect();

        var config = context
            .AnalyzerConfigOptionsProvider.Combine(links)
            .Select(
                static (pair, _) =>
                {
                    var (provider, linked) = pair;

                    provider.GlobalOptions.TryGetValue(
                        "build_property.RootNamespace",
                        out var rootNamespace
                    );

                    provider.GlobalOptions.TryGetValue(
                        "build_property.ProjectDir",
                        out var projectDir
                    );

                    provider.GlobalOptions.TryGetValue(
                        "build_property.GoodbNamingConvention",
                        out var naming
                    );

                    provider.GlobalOptions.TryGetValue(
                        $"build_property.{TypeAccessibilities.PropertyName}",
                        out var accessibility
                    );

                    provider.GlobalOptions.TryGetValue(
                        $"build_property.{TargetDatabases.HandedOverPropertyName}",
                        out var databases
                    );

                    provider.GlobalOptions.TryGetValue(
                        $"build_property.{TargetDatabases.FormerPropertyName}",
                        out var formerDatabase
                    );

                    var said = TargetDatabases.Parse(databases, formerDatabase);

                    return new ProjectSettings(
                        rootNamespace,
                        projectDir,
                        NamingConventions.Parse(naming),
                        new EquatableArray<FileLink>([.. linked])
                    )
                    {
                        Accessibility = TypeAccessibilities.Parse(accessibility),
                        Database = said.Database,
                        DatabasesProblem = said.Problem,
                    };
                }
            )
            .WithTrackingName(TrackingNames.Config);

        context.RegisterSourceOutput(
            config.Combine(goqlTexts.Collect().Select(static (x, _) => x.Length > 0)),
            static (productionContext, pair) =>
            {
                foreach (var diagnostic in pair.Left.Problems(hasSources: pair.Right))
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        // A file is read once, however often it is listed and by however many paths: its sources would have the same
        // names.
        var files = goqlTexts
            .Select(
                static (text, cancellationToken) =>
                    new DslFile(
                        text.Path,
                        text.GetText(cancellationToken)?.ToString() ?? string.Empty
                    )
            )
            .Collect()
            .Combine(config)
            .SelectMany(
                static (pair, _) =>
                    GivenFiles.ReadOnce(pair.Left, pair.Right, x => x.Path, x => x.Text)
            );

        context.RegisterSourceOutput(
            files,
            static (productionContext, file) =>
            {
                foreach (
                    var warning in LineEndWarnings.Of(file.Path, file.Text, isMigration: false)
                )
                {
                    productionContext.ReportDiagnostic(warning.ToDiagnostic());
                }
            }
        );

        // 035: an alias serves every file of its module, so the names are read from all files before any file is.
        var declaredNames = files.Select(
            static (file, _) => (File: file, Names: FileDeclarations.Read(file.Path, file.Text))
        );

        var projectNames = declaredNames
            .Select(static (file, _) => file.Names)
            .Collect()
            .Select(static (all, _) => ProjectNames.Resolve(all))
            .WithTrackingName(TrackingNames.ProjectNames);

        // 045: the compiler demands the interface of every converter that a scalar names, used or not.
        context.RegisterSourceOutput(
            projectNames.Select(
                static (names, _) =>
                    ConverterDemandWriter.Emit(
                        names
                            .Files.SelectMany(x => x.Module.Scalars)
                            .Select(x => x.CSharp)
                            .OfType<CSharpType>()
                    )
            ),
            static (productionContext, source) =>
            {
                if (source is not null)
                {
                    productionContext.AddSource("__GoodbConverters.g.cs", source);
                }
            }
        );

        var namedFiles = files
            .Combine(projectNames)
            .Select(static (pair, _) => new NamedFile(pair.Left, pair.Right.Of(pair.Left.Path)));

        // 049: what a file takes of the declarations of others, and the records (055), which serve every file of their
        // module. A file is read again only when what it takes changes.
        // It hangs from the files alone, and not from their names, so that the graph stays shallow: a driver that tracks
        // its steps walks every path of it.
        var declarations = declaredNames
            .Collect()
            .Select(static (all, _) => ProjectDeclarationsOf(all))
            .WithTrackingName(TrackingNames.ProjectDeclarations);

        var parsedSchemas = namedFiles
            .WithTrackingName(TrackingNames.LoadDslFiles)
            .Combine(declarations)
            .Select(
                static (pair, _) =>
                {
                    var named = pair.Left with { Names = pair.Right.NamesOf(pair.Left.Names) };

                    return (
                        Named: named,
                        Imports: pair.Right.ImportsOf(
                            FileDeclarations.Read(named.File.Path, named.File.Text),
                            named.Names.Module
                        )
                    );
                }
            )
            .Combine(config.Select(static (x, _) => (x.Naming, x.Database)))
            .Select(
                static (pair, _) =>
                    SchemaReader.ReadBesideUnits(
                        pair.Left.Named.File.Path,
                        pair.Left.Named.File.Text,
                        pair.Right.Naming,
                        pair.Right.Database,
                        pair.Left.Named.Names,
                        pair.Left.Imports
                    )
            )
            .WithTrackingName(TrackingNames.ParseSchema);

        // The references are followed over the files once all of them are read. One node holds them all: each fan-out
        // that is collected again multiplies the paths that a driver which tracks its steps walks.
        var declaredSchemas = parsedSchemas
            .Collect()
            .Combine(config.Select(static (x, _) => (x.Naming, x.Database)))
            .Select(
                static (pair, _) =>
                    new EquatableArray<SchemaModel>([
                        .. SchemaLinker.Link(pair.Left, pair.Right.Naming, pair.Right.Database),
                    ])
            )
            .WithTrackingName(TrackingNames.LinkSchema);

        context.RegisterSourceOutput(
            declaredSchemas.Combine(config),
            static (productionContext, pair) =>
            {
                var (allSchemas, generatorConfig) = pair;

                var clashes = EntityDeclarations.Clashes(allSchemas, generatorConfig);

                foreach (var diagnostic in clashes)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        var schemas = declaredSchemas
            .Combine(config.Select(static (x, _) => (x.Naming, x.Database)))
            .SelectMany(
                static (pair, _) =>
                    ModuleFunctions.Shared(
                        EntityDeclarations.FirstOfEach(pair.Left),
                        pair.Right.Naming,
                        pair.Right.Database
                    )
            )
            .WithTrackingName(TrackingNames.FirstDeclarations);

        // 022: a group may be split over files, so what they share is emitted, and their names checked, from the
        // names every file declares.
        var unitDeclarations = namedFiles
            .Select(static (file, _) => BuildDeclarations(file))
            .WithTrackingName(TrackingNames.DeclareUnits);

        // 042: a name of a function is taken or not by what every file of the module declares.
        context.RegisterSourceOutput(
            declaredSchemas.Combine(unitDeclarations.Collect()),
            static (productionContext, pair) =>
            {
                foreach (
                    var diagnostic in FunctionNameRules
                        .Problems(pair.Left, pair.Right)
                        .Concat(ComputedMemberNameRules.Problems([.. pair.Left]))
                )
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        // ORM548: what is not generated, or is generated under another name of a file, so that the generator goes on.
        var clashingNames = declaredSchemas
            .Combine(config)
            .Select(
                static (pair, _) =>
                    new EquatableArray<ClashingName>([
                        .. GeneratedNameRules.Clashes(pair.Left, pair.Right).Select(x => x.Later),
                    ])
            )
            .WithTrackingName(TrackingNames.ClashingNames);

        // Every other name that is taken, by a key, a class or a unit (#251).
        var withheldDeclarations = declaredSchemas
            .Combine(unitDeclarations.Collect())
            .Combine(config)
            .Select(
                static (pair, _) => TakenNames.Withheld(pair.Left.Left, pair.Left.Right, pair.Right)
            )
            .WithTrackingName(TrackingNames.WithheldDeclarations);

        var declaredEntities = schemas
            .Select(static (schema, _) => DeclaredEntities.Of(schema))
            .WithTrackingName(TrackingNames.DeclareEntities);

        // The names of generated files that two sources claim; only then is something added to a name.
        var sharedNames = unitDeclarations
            .Collect()
            .Combine(declaredEntities.Collect())
            .Combine(config)
            .Select(static (pair, _) => SharedStems(pair.Left.Left, pair.Left.Right, pair.Right))
            .WithTrackingName(TrackingNames.SharedFileNames);

        context.RegisterSourceOutput(
            schemas
                .Combine(config)
                .Combine(sharedNames)
                .Combine(clashingNames)
                .Combine(withheldDeclarations),
            static (productionContext, pair) =>
            {
                var ((((schema, generatorConfig), shared), clashing), withheld) = pair;

                foreach (
                    var diagnostic in SchemaReader.ProblemsOf(
                        schema,
                        generatorConfig.Naming,
                        generatorConfig.Database
                    )
                )
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (!schema.IsValid)
                {
                    return;
                }

                var @namespace = generatorConfig.NamespaceOf(schema.FilePath, schema.ModuleName);

                // What its references reach, in its own file and in others (049).
                var targets = ReferenceTargets.Of(schema.Reachable);

                bool IsClashing(ClashKind kind, string declared, bool isSameType) =>
                    clashing.Contains(
                        new ClashingName(kind, declared, schema.FilePath, isSameType)
                    );

                foreach (var item in schema.Records)
                {
                    if (withheld.Holds(DeclaredTypeKind.Record, schema, item.Name))
                    {
                        continue;
                    }

                    productionContext.AddSource(
                        SourceFile.Record(@namespace, item.Name, schema.FilePath).HintName(shared),
                        RecordEmitter.Emit(
                            @namespace,
                            item,
                            targets,
                            generatorConfig,
                            schema.ModuleName
                        )
                    );
                }

                // Of this file alone: its bindings are emitted per file and must stay so. Abstract entities (US5) emit
                // no type and no table.
                foreach (
                    var (entity, createTable) in DatabaseLowering.TablesOf(
                        schema,
                        targets,
                        generatorConfig.Naming
                    )
                )
                {
                    var policed = RecordsOfPolicies(createTable, entity, schema, generatorConfig);

                    // The table of a collection has no type, only what creates it (048).
                    if (entity.CollectionOwner is not null)
                    {
                        if (IsClashing(ClashKind.Table, entity.Name, isSameType: true))
                        {
                            continue;
                        }

                        var table = CollectionTables.NameOf(entity);

                        // One that differs from another in case alone is given another file than that one.
                        if (IsClashing(ClashKind.Table, entity.Name, isSameType: false))
                        {
                            table += "." + StableHash.Of(table);
                        }

                        var tableFile = SourceFile.CollectionTable(
                            @namespace,
                            table,
                            schema.FilePath
                        );

                        AddWithSql(
                            productionContext,
                            tableFile,
                            @namespace,
                            shared,
                            generatorConfig,
                            texts =>
                                CollectionTableBindingEmitter.Emit(
                                    @namespace,
                                    entity,
                                    createTable,
                                    policed,
                                    texts
                                )
                        );

                        continue;
                    }

                    var entitySkippedKeys = new HashSet<string>(
                        withheld
                            .Keys.Where(x =>
                                x.Kind == KeyClashKind.EntityKey
                                && x.SchemaPath == schema.FilePath
                                && x.EntityName == entity.Name
                            )
                            .Select(x => x.TypeName),
                        StringComparer.Ordinal
                    );

                    if (withheld.Holds(DeclaredTypeKind.Entity, schema, entity.Name))
                    {
                        var keys = EntityEmitter.EmitKeysAlone(
                            @namespace,
                            entity,
                            targets,
                            generatorConfig,
                            entitySkippedKeys
                        );

                        if (keys is not null)
                        {
                            productionContext.AddSource(
                                SourceFile
                                    .Entity(@namespace, entity.Name, schema.FilePath)
                                    .HintName(shared),
                                keys
                            );
                        }

                        continue;
                    }

                    var hasKeyType = !entitySkippedKeys.Contains(
                        EntityKeyProperties.TypeName(entity.Name)
                    );

                    var extensionsName = ReferenceKeyTypes.KeyExtensionsTypeName(schema.ModuleName);

                    var hasKeyExtensions = !withheld.Keys.Contains(
                        ClashingKey.ForKeyExtensions(@namespace, extensionsName)
                    );

                    productionContext.AddSource(
                        SourceFile
                            .Entity(@namespace, entity.Name, schema.FilePath)
                            .HintName(shared),
                        EntityEmitter.Emit(
                            @namespace,
                            entity,
                            targets,
                            generatorConfig,
                            schema.ModuleName,
                            entitySkippedKeys.Count > 0 ? entitySkippedKeys : null
                        )
                    );

                    if (IsClashing(ClashKind.Binding, entity.Name, isSameType: true))
                    {
                        continue;
                    }

                    AddWithSql(
                        productionContext,
                        SourceFile.Binding(@namespace, entity.Name, schema.FilePath),
                        @namespace,
                        shared,
                        generatorConfig,
                        texts =>
                            EntityBindingEmitter.Emit(
                                @namespace,
                                entity,
                                createTable,
                                targets,
                                generatorConfig.Naming,
                                policed,
                                texts,
                                generatorConfig.Accessibility,
                                schema.ModuleName,
                                hasKeyType,
                                hasKeyExtensions
                            )
                    );
                }
            }
        );

        // 041: one record per module, whichever of its files declare the values.
        context.RegisterSourceOutput(
            schemas.Collect().Combine(config).Combine(sharedNames),
            static (productionContext, pair) =>
            {
                var ((allSchemas, generatorConfig), shared) = pair;

                foreach (
                    var module in allSchemas
                        .Where(x => x.Sessions.Count > 0)
                        .GroupBy(x => x.ModuleName)
                        .Select(x => x.First())
                )
                {
                    var record = SessionRecord.Of(module)!;
                    var @namespace = record.NamespaceIn(generatorConfig);

                    productionContext.AddSource(
                        SourceFile.SessionValues(@namespace, record).HintName(shared),
                        SessionValuesEmitter.Emit(
                            @namespace,
                            record,
                            [.. module.Sessions],
                            generatorConfig.Accessibility
                        )
                    );
                }
            }
        );

        // Feature 014: emit one dialect-neutral schema snapshot across ALL modules, registered into
        // SchemaSnapshotRegistry at module init (reflection-free). Projected from the same CreateTable IR
        // the bindings render, so the migration tool's model matches the generated DDL by construction.
        // specs/031: the snapshot also carries the text of every file, which the tool reads with the parser of the build.
        var sources = files
            .Combine(config)
            .Select(static (pair, _) => SourceOf(pair.Left, pair.Right))
            .Collect();

        context.RegisterSourceOutput(
            schemas.Collect().Combine(config).Combine(sources),
            static (productionContext, pair) =>
            {
                var ((allSchemas, generatorConfig), schemaSources) = pair;

                var tables = DatabaseLowering
                    .Lower([.. allSchemas.Where(x => x.IsValid)], generatorConfig.Naming)
                    .Tables;

                // Without a table, a schema that does not read generates nothing, as ever.
                if (tables.Count == 0 && allSchemas.Any(x => !x.IsValid))
                {
                    return;
                }

                var source = SchemaSnapshotEmitter.Emit(
                    tables,
                    schemaSources,
                    ProjectExtensions.Of(allSchemas.Where(x => x.IsValid))
                );

                if (source is not null)
                {
                    productionContext.AddSource("__GoodbSchemaSnapshot.g.cs", source);
                }
            }
        );

        MigrationChecks.Register(context, config);

        // Gathered once for every file of units.
        var entities = schemas
            .Collect()
            .Combine(config)
            .Combine(withheldDeclarations)
            .Select(
                static (pair, cancellationToken) =>
                    EntitiesWithViews.Of(
                        pair.Left.Left,
                        pair.Left.Right,
                        withheld: pair.Right,
                        cancellationToken: cancellationToken
                    )
            );

        context.RegisterSourceOutput(
            entities.Combine(declaredSchemas).Combine(schemas.Collect()),
            static (productionContext, pair) =>
            {
                var ((projectEntities, allSchemas), shared) = pair;

                // The indexes over computed members have their names once the functions are shared (106).
                var clashes = RelationNameRules.OfViews(
                    projectEntities.Views.Views,
                    shared,
                    projectEntities.Settings
                );

                var ofRows = RowMemberNameRules
                    .Problems([.. allSchemas], projectEntities)
                    .Concat(KeptMemberRules.Problems([.. allSchemas], projectEntities));

                var ofCase = CheckCaseWarnings.Problems(shared, projectEntities.Settings.Database);

                foreach (var diagnostic in clashes.Concat(ofRows).Concat(ofCase))
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        // What is wrong with the views, which the entities of the project say as they give them their members (099).
        context.RegisterSourceOutput(
            entities.Combine(sharedNames).Combine(clashingNames),
            static (productionContext, pair) =>
            {
                var ((projectEntities, shared), clashing) = pair;

                foreach (var diagnostic in projectEntities.Views.Problems)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (projectEntities.Views.Views.Count == 0)
                {
                    return;
                }

                var targets = projectEntities.PlacedTargets();

                foreach (var view in projectEntities.Views.Views)
                {
                    AddView(productionContext, view, projectEntities, targets, shared, clashing);
                }
            }
        );

        // 103: what is wrong with a body is told in it once, whatever calls it.
        context.RegisterSourceOutput(
            entities,
            static (productionContext, projectEntities) =>
            {
                foreach (var diagnostic in projectEntities.Functions.Written.Problems)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        // Query files (.goql) compile to ISession extension methods carrying build-time SQL (US3). They
        // resolve their selected entity against the full set of parsed schemas (combined here).
        var queries = namedFiles
            .WithTrackingName(TrackingNames.LoadQueryFiles)
            .Select(static (file, _) => BuildQueries(file))
            .WithTrackingName(TrackingNames.ParseQueries);

        context.RegisterSourceOutput(
            queries.Combine(entities).Combine(sharedNames),
            static (productionContext, pair) =>
            {
                var ((queryFile, projectEntities), shared) = pair;
                var generatorConfig = projectEntities.Settings;

                foreach (var diagnostic in queryFile.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (!queryFile.IsValid)
                {
                    return;
                }

                var @namespace = generatorConfig.NamespaceOf(
                    queryFile.FilePath,
                    queryFile.ModuleName
                );

                var judged = OfWholeFile(QueryJudge.Judge(queryFile, projectEntities));

                foreach (var diagnostic in judged.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                AddWithSql(
                    productionContext,
                    SourceFile.Queries(@namespace, queryFile.ModuleName, queryFile.FilePath),
                    @namespace,
                    shared,
                    generatorConfig,
                    texts =>
                        QueryEmitter.Emit(
                            @namespace,
                            queryFile.ModuleName,
                            OfTheirNames(judged, projectEntities.Withheld),
                            generatorConfig.Naming,
                            projectEntities.Policed,
                            generatorConfig.Accessibility,
                            texts
                        )
                );
            }
        );

        // Where the entities are named is read apart, so that moving one reruns no declaration of a group.
        var namespaceProblems = unitDeclarations
            .Collect()
            .Combine(
                schemas.Select(static (schema, _) => DeclaredEntities.Placed(schema)).Collect()
            )
            .Combine(config)
            .Select(
                static (pair, _) =>
                    new EquatableArray<DiagnosticInfo>([
                        .. NamespaceUnits
                            .Of(pair.Left.Left, pair.Left.Right, pair.Right)
                            .SelectMany(x => x.Problems()),
                    ])
            );

        context.RegisterSourceOutput(
            namespaceProblems,
            static (productionContext, problems) =>
            {
                foreach (var diagnostic in problems)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        context.RegisterSourceOutput(
            unitDeclarations
                .Collect()
                .Combine(declaredEntities.Collect())
                .Combine(config)
                .Combine(sharedNames)
                .WithTrackingName(TrackingNames.GroupInputs),
            static (productionContext, pair) =>
            {
                var (((files, entities), generatorConfig), shared) = pair;

                foreach (var scope in NamespaceUnits.Of(files, entities, generatorConfig))
                {
                    if (
                        GroupDeclarationEmitter.Emit(scope, generatorConfig.Accessibility) is
                        { } source
                    )
                    {
                        productionContext.AddSource(
                            SourceFile.Groups(scope.Namespace).HintName(shared),
                            source
                        );
                    }
                }
            }
        );

        // Command files (.goql) compile to ISession write-command extension methods carrying build-time SQL
        // (002 fork, FR-002). Same files as queries; the command parser extracts `command` blocks.
        var commands = namedFiles
            .WithTrackingName(TrackingNames.LoadCommandFiles)
            .Select(static (file, _) => BuildCommands(file))
            .WithTrackingName(TrackingNames.ParseCommands);

        context.RegisterSourceOutput(
            commands.Combine(entities).Combine(sharedNames),
            static (productionContext, pair) =>
            {
                var ((commandFile, projectEntities), shared) = pair;
                var generatorConfig = projectEntities.Settings;

                foreach (var diagnostic in commandFile.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (!commandFile.IsValid || commandFile.Commands.Count == 0)
                {
                    return;
                }

                var @namespace = generatorConfig.NamespaceOf(
                    commandFile.FilePath,
                    commandFile.ModuleName
                );

                var judged = OfWholeFile(MutationJudge.Judge(commandFile, projectEntities));

                foreach (var diagnostic in judged.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                AddWithSql(
                    productionContext,
                    SourceFile.Commands(@namespace, commandFile.ModuleName, commandFile.FilePath),
                    @namespace,
                    shared,
                    generatorConfig,
                    texts =>
                        CommandEmitter.Emit(
                            @namespace,
                            commandFile.ModuleName,
                            OfTheirNames(judged, projectEntities.Withheld),
                            projectEntities.Policed,
                            generatorConfig.Accessibility,
                            texts
                        )
                );
            }
        );
    }

    // The class of a view, which is that of an entity without a key, and what creates it (099).
    private static void AddView(
        SourceProductionContext productionContext,
        ResolvedView view,
        ProjectEntities project,
        ReferenceTargets targets,
        EquatableArray<string> shared,
        EquatableArray<ClashingName> clashing
    )
    {
        var settings = project.Settings;
        var @namespace = settings.NamespaceOf(view.FilePath, view.Module);
        var name = view.Model.Name;

        productionContext.AddSource(
            SourceFile.Entity(@namespace, name, view.FilePath).HintName(shared),
            EntityEmitter.Emit(@namespace, view.Model, targets, settings, view.Module)
        );

        if (
            clashing.Contains(
                new ClashingName(ClashKind.Binding, name, view.FilePath, IsSameType: true)
            )
        )
        {
            return;
        }

        AddWithSql(
            productionContext,
            SourceFile.Binding(@namespace, name, view.FilePath),
            @namespace,
            shared,
            settings,
            texts =>
                ViewBindingEmitter.Emit(
                    view,
                    settings,
                    createsSchema: !project.HasTableIn(view.Name.Schema!),
                    texts
                )
        );
    }

    // Writes a file and, beside it, the SQL that it asks for of each of several databases (095).
    private static void AddWithSql(
        SourceProductionContext context,
        SourceFile file,
        string @namespace,
        EquatableArray<string> shared,
        ProjectSettings config,
        Func<SqlTexts, string?> emit
    )
    {
        var texts = new SqlTexts(file.SqlTypeName(@namespace, shared), config.Database);

        if (emit(texts) is not { } source)
        {
            return;
        }

        context.AddSource(file.HintName(shared), source);

        foreach (var (part, sql) in texts.Files(@namespace))
        {
            context.AddSource(file.With(part).HintName(shared), sql);
        }
    }

    // The queries of a file are written as one class, so nothing is taken of them where one reaches an entity that
    // lacks members (035).
    private static JudgedQueries OfWholeFile(JudgedQueries judged) =>
        judged.ReachesLackingEntity ? JudgedQueries.Nothing : judged;

    // The same of its mutations.
    private static JudgedMutations OfWholeFile(JudgedMutations judged) =>
        judged.ReachesLackingEntity ? JudgedMutations.Nothing : judged;

    // Those whose names are their own (#251).
    private static JudgedQueries OfTheirNames(
        JudgedQueries judged,
        WithheldDeclarations withheld
    ) =>
        judged with
        {
            Queries = [.. judged.Queries.Where(x => !withheld.HoldsUnit(x.Query.NameLocation))],
            Rowless = [.. judged.Rowless.Where(x => !withheld.HoldsUnit(x.Query.NameLocation))],
        };

    private static IReadOnlyList<PlannedMutation> OfTheirNames(
        JudgedMutations judged,
        WithheldDeclarations withheld
    ) => [.. judged.Mutations.Where(x => !withheld.HoldsUnit(x.Terminal.Command.NameLocation))];

    private static ProjectDeclarations ProjectDeclarationsOf(
        IReadOnlyList<(DslFile File, FileDeclarations Names)> files
    )
    {
        var names = ProjectNames.Resolve([.. files.Select(x => x.Names)]);

        return ProjectDeclarations.Of([
            .. files.Select(x => new DeclaringFile(
                x.File.Path,
                x.File.Text,
                x.Names,
                names.Of(x.File.Path)
            )),
        ]);
    }

    // None for a table without a policy.
    private static IReadOnlyList<string> RecordsOfPolicies(
        CreateTableStatement createTable,
        EntityModel entity,
        SchemaModel schema,
        ProjectSettings settings
    ) =>
        createTable.Policies.Count == 0
            ? []
            : SessionValueAccess.RecordsOf(
                settings,
                entity,
                schema.ModuleName,
                schema.SeenSessions
            );

    private static SchemaSourceFile SourceOf(DslFile file, ProjectSettings config) =>
        new(config.PathInProject(file.Path), file.Text, NamingConventions.Written(config.Naming));

    // Each file counts for both kinds of units, whether it has them or not: a name counted and not used costs a hash in
    // another name, and one used and not counted costs every generated file.
    private static EquatableArray<string> SharedStems(
        IEnumerable<UnitDeclarations> files,
        IEnumerable<DeclaredEntities> entities,
        ProjectSettings config
    )
    {
        var units = files.SelectMany(file =>
        {
            var @namespace = config.NamespaceOf(file.FilePath, file.ModuleName);

            return new[]
            {
                SourceFile.Queries(@namespace, file.ModuleName, file.FilePath),
                SourceFile.Commands(@namespace, file.ModuleName, file.FilePath),
                SourceFile.Groups(@namespace),
            };
        });

        var types = entities.SelectMany(file =>
        {
            var @namespace = config.NamespaceOf(file.FilePath, file.ModuleName);

            return file
                .Names.SelectMany(name =>
                    new[]
                    {
                        SourceFile.Entity(@namespace, name, file.FilePath),
                        SourceFile.Binding(@namespace, name, file.FilePath),
                    }
                )
                .Concat(
                    file.Records.Select(x => SourceFile.Record(@namespace, x.Name, file.FilePath))
                );
        });

        var sessionRecords = entities
            .Select(x => x.SessionRecord)
            .OfType<SessionRecord>()
            .Select(x => SourceFile.SessionValues(x.NamespaceIn(config), x));

        var written = units.Concat(types).Concat(sessionRecords).ToList();

        return SourceFile.SharedStems([
            .. written,
            .. written.SelectMany(x => SqlTexts.Parts.Select(x.With)),
        ]);
    }

    // 003: one unified pass per .goql produces both reads and writes; we project to QueryFile/CommandFile so
    // the emitters read one kind each. Diagnostics are carried on the query side only, so each parse diagnostic is
    // reported exactly once.
    private static QueryFile BuildQueries(NamedFile named)
    {
        var (file, names) = named;

        return QueryFile.Of(file.Path, UnitParser.Parse(file.Path, file.Text, names.Module));
    }

    // A file with a syntax error emits no unit, so it declares none and writes none. That is decided here: the library
    // judges every unit the parser kept.
    private static UnitDeclarations BuildDeclarations(NamedFile named)
    {
        var parse = UnitParser.Parse(named.File.Path, named.File.Text, named.Names.Module);

        return UnitDeclarations.Of(named.File.Path, WithoutUnitsOfABrokenFile(parse));
    }

    // A condition that does not parse is missing from its command: a `delete` would lose its filter.
    private static CommandFile BuildCommands(NamedFile named)
    {
        var (file, names) = named;
        var parse = UnitParser.Parse(file.Path, file.Text, names.Module);

        return CommandFile.Of(file.Path, WithoutUnitsOfABrokenFile(parse));
    }

    private static UnitParseResult WithoutUnitsOfABrokenFile(UnitParseResult parse) =>
        parse.IsOfABrokenFile ? parse with { Queries = [], Commands = [] } : parse;
}

/// <summary>An equatable model of one loaded GoodbQL file (path + content).</summary>
/// <param name="Path">The file path.</param>
/// <param name="Text">The file contents.</param>
internal readonly record struct DslFile(string Path, string Text);

/// <summary>A file with what it takes from its module (035).</summary>
internal readonly record struct NamedFile(DslFile File, FileNames Names);

/// <summary>Stable pipeline step names used by cacheability tests (research §8).</summary>
internal static class TrackingNames
{
    /// <summary>The step that loads GoodbQL files from additional texts.</summary>
    public const string LoadDslFiles = "LoadDslFiles";

    /// <summary>The step that parses + validates a schema file.</summary>
    public const string ParseSchema = "ParseSchema";

    /// <summary>The step that reads what files take from the declarations of others.</summary>
    public const string ProjectDeclarations = "ProjectDeclarations";

    /// <summary>The step that follows the references of each schema over the files.</summary>
    public const string LinkSchema = "LinkSchema";

    /// <summary>The step that keeps the first declaration of each entity.</summary>
    public const string FirstDeclarations = "FirstDeclarations";

    /// <summary>The step that loads GoodbQL query files from additional texts.</summary>
    public const string LoadQueryFiles = "LoadQueryFiles";

    /// <summary>The step that parses a query file.</summary>
    public const string ParseQueries = "ParseQueries";

    /// <summary>The step that lists the units a file declares.</summary>
    public const string DeclareUnits = "DeclareUnits";

    /// <summary>The step that lists the entities a file declares.</summary>
    public const string DeclareEntities = "DeclareEntities";

    /// <summary>The step that finds what would be generated under a name that is taken (048).</summary>
    public const string ClashingNames = "ClashingNames";

    /// <summary>The step that finds what is not generated because its name is taken (086, #251).</summary>
    public const string WithheldDeclarations = "WithheldDeclarations";

    /// <summary>The step that gathers what the declarations and name rules of groups depend on.</summary>
    public const string GroupInputs = "GroupInputs";

    /// <summary>The step that finds the names of generated files that two of them would have.</summary>
    public const string SharedFileNames = "SharedFileNames";

    /// <summary>The step that loads GoodbQL command files from additional texts.</summary>
    public const string LoadCommandFiles = "LoadCommandFiles";

    /// <summary>The step that parses a command file.</summary>
    public const string ParseCommands = "ParseCommands";

    /// <summary>The step that resolves the names that each module declares.</summary>
    public const string ProjectNames = "ProjectNames";

    /// <summary>The step that loads the migrations and the lock.</summary>
    public const string LoadMigrationFiles = "LoadMigrationFiles";

    /// <summary>The step that reads what the migrations and the lock show.</summary>
    public const string CheckMigrations = "CheckMigrations";

    /// <summary>The step that parses a migration.</summary>
    public const string ParseMigrations = "ParseMigrations";

    /// <summary>The step that replays the migrations.</summary>
    public const string ReplayMigrations = "ReplayMigrations";

    /// <summary>The step that projects build configuration (root namespace, project dir).</summary>
    public const string Config = "Config";
}
