using System.Linq;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Groups;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Query;
using Goodb.SourceGeneration.Schema;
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
        var config = context
            .AnalyzerConfigOptionsProvider.Select(
                static (provider, _) =>
                {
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
                    return new GeneratorConfig(
                        rootNamespace,
                        projectDir,
                        NamingConventions.Parse(naming)
                    );
                }
            )
            .WithTrackingName(TrackingNames.Config);

        var declaredSchemas = context
            .AdditionalTextsProvider.Where(static text =>
                text.Path.EndsWith(".goql", StringComparison.Ordinal)
            )
            .Select(
                static (text, cancellationToken) =>
                    new DslFile(
                        text.Path,
                        text.GetText(cancellationToken)?.ToString() ?? string.Empty
                    )
            )
            .WithTrackingName(TrackingNames.LoadDslFiles)
            .Combine(config.Select(static (x, _) => x.Naming))
            .Select(static (pair, _) => BuildSchema(pair.Left, pair.Right))
            .WithTrackingName(TrackingNames.ParseSchema);

        context.RegisterSourceOutput(
            declaredSchemas.Collect().Combine(config),
            static (productionContext, pair) =>
            {
                var (allSchemas, generatorConfig) = pair;

                var clashes = EntityDeclarations
                    .Repeated(allSchemas)
                    .Concat(EntityDeclarations.DisagreeingOnSchema(allSchemas))
                    .Concat(EntityDeclarations.SharingATable(allSchemas, generatorConfig.Naming));

                foreach (var diagnostic in clashes)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        var schemas = declaredSchemas
            .Collect()
            .SelectMany(static (all, _) => EntityDeclarations.FirstOfEach(all))
            .WithTrackingName(TrackingNames.FirstDeclarations);

        context.RegisterSourceOutput(
            schemas.Combine(config),
            static (productionContext, pair) =>
            {
                var (schema, generatorConfig) = pair;

                foreach (var diagnostic in schema.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (!schema.IsValid)
                {
                    return;
                }

                var @namespace = Naming.ComputeNamespace(
                    generatorConfig.RootNamespace,
                    generatorConfig.ProjectDir,
                    schema.FilePath,
                    schema.ModuleName
                );

                // The module maps to a database schema (FR-045); its name follows the active convention.
                var schemaName = NamingConventions.Resolve(
                    schema.ModuleName,
                    null,
                    generatorConfig.Naming
                );

                // A reference only reaches entities of its own file (ORM002), so a namesake in another module never
                // types it.
                var refPkDslTypes = EntityColumns.KeyTypes(schema.Entities);

                var tables = schema
                    .Entities.Where(x => !x.IsAbstract)
                    .Select(x =>
                        (
                            Entity: x,
                            Table: EntityBindingEmitter.BuildCreateTable(
                                x,
                                schemaName,
                                generatorConfig.Naming,
                                schema.Entities
                            )
                        )
                    );

                foreach (var problem in RelationNameRules.Problems(tables))
                {
                    productionContext.ReportDiagnostic(problem.ToDiagnostic());
                }

                foreach (var entity in schema.Entities)
                {
                    // Abstract entities (US5) are inheritance templates: their members/constraints are
                    // flattened into concrete entities at parse time, so they emit no type and no table.
                    if (entity.IsAbstract)
                    {
                        continue;
                    }

                    foreach (
                        var problem in ColumnNameRules
                            .FindColumnCollisions(entity, generatorConfig.Naming)
                            .Concat(
                                ColumnNameRules.FindSystemColumns(entity, generatorConfig.Naming)
                            )
                    )
                    {
                        productionContext.ReportDiagnostic(problem.ToDiagnostic());
                    }

                    productionContext.AddSource(
                        Naming.HintName(@namespace, entity.Name),
                        EntityEmitter.Emit(@namespace, entity, refPkDslTypes)
                    );

                    productionContext.AddSource(
                        Naming.HintName(@namespace, entity.Name + ".Binding"),
                        EntityBindingEmitter.Emit(
                            @namespace,
                            entity,
                            schemaName,
                            generatorConfig.Naming,
                            schema.Entities
                        )
                    );
                }
            }
        );

        // Feature 014: emit one dialect-neutral schema snapshot across ALL modules, registered into
        // SchemaSnapshotRegistry at module init (reflection-free). Projected from the same CreateTable IR
        // the bindings render, so the migration tool's model matches the generated DDL by construction.
        context.RegisterSourceOutput(
            schemas.Collect().Combine(config),
            static (productionContext, pair) =>
            {
                var (allSchemas, generatorConfig) = pair;

                var tables = new List<CreateTableStatement>();

                foreach (var schema in allSchemas)
                {
                    if (!schema.IsValid)
                    {
                        continue;
                    }

                    var schemaName = NamingConventions.Resolve(
                        schema.ModuleName,
                        null,
                        generatorConfig.Naming
                    );

                    foreach (var entity in schema.Entities)
                    {
                        if (entity.IsAbstract)
                        {
                            continue;
                        }

                        tables.Add(
                            EntityBindingEmitter.BuildCreateTable(
                                entity,
                                schemaName,
                                generatorConfig.Naming,
                                schema.Entities
                            )
                        );
                    }
                }

                var source = SchemaSnapshotEmitter.Emit(tables);
                if (source is not null)
                {
                    productionContext.AddSource("__GoodbSchemaSnapshot.g.cs", source);
                }
            }
        );

        // Query files (.dql) compile to ISession extension methods carrying build-time SQL (US3). They
        // resolve their selected entity against the full set of parsed schemas (combined here).
        var queries = context
            .AdditionalTextsProvider.Where(static text =>
                text.Path.EndsWith(".goql", StringComparison.Ordinal)
            )
            .Select(
                static (text, cancellationToken) =>
                    new DslFile(
                        text.Path,
                        text.GetText(cancellationToken)?.ToString() ?? string.Empty
                    )
            )
            .WithTrackingName(TrackingNames.LoadQueryFiles)
            .Select(static (file, _) => BuildQueries(file))
            .WithTrackingName(TrackingNames.ParseQueries);

        context.RegisterSourceOutput(
            queries.Combine(schemas.Collect()).Combine(config),
            static (productionContext, pair) =>
            {
                var ((queryFile, allSchemas), generatorConfig) = pair;

                foreach (var diagnostic in queryFile.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (!queryFile.IsValid)
                {
                    return;
                }

                var @namespace = Naming.ComputeNamespace(
                    generatorConfig.RootNamespace,
                    generatorConfig.ProjectDir,
                    queryFile.FilePath,
                    queryFile.ModuleName
                );

                var entities = new EntityCatalog(allSchemas, generatorConfig, @namespace);

                var (source, diagnostics) = QueryEmitter.Emit(
                    @namespace,
                    queryFile,
                    entities,
                    generatorConfig.Naming
                );

                foreach (var diagnostic in diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (source is not null)
                {
                    var className = Naming.ToPascalCase(queryFile.ModuleName) + "Queries";
                    var fileName = System.IO.Path.GetFileNameWithoutExtension(queryFile.FilePath);
                    productionContext.AddSource(
                        $"{@namespace}.{className}.{fileName}.g.cs",
                        source
                    );
                }
            }
        );

        // 022: a group may be split over files, so what they share is emitted, and their names checked, from the
        // names every file declares.
        var unitDeclarations = context
            .AdditionalTextsProvider.Where(static text =>
                text.Path.EndsWith(".goql", StringComparison.Ordinal)
            )
            .Select(
                static (text, cancellationToken) =>
                    new DslFile(
                        text.Path,
                        text.GetText(cancellationToken)?.ToString() ?? string.Empty
                    )
            )
            .Select(static (file, _) => BuildDeclarations(file))
            .WithTrackingName(TrackingNames.DeclareUnits);

        var declaredEntities = schemas
            .Select(static (schema, _) => DeclaredEntities.Of(schema))
            .WithTrackingName(TrackingNames.DeclareEntities);

        context.RegisterSourceOutput(
            unitDeclarations
                .Collect()
                .Combine(declaredEntities.Collect())
                .Combine(config)
                .WithTrackingName(TrackingNames.GroupInputs),
            static (productionContext, pair) =>
            {
                var ((files, entities), generatorConfig) = pair;

                foreach (var scope in NamespaceUnits.Of(files, entities, generatorConfig))
                {
                    foreach (
                        var diagnostic in UnitNameRules
                            .Check(scope)
                            .Concat(NamespaceTypeRules.Check(scope))
                    )
                    {
                        productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                    }

                    if (GroupDeclarationEmitter.Emit(scope) is { } source)
                    {
                        productionContext.AddSource($"{scope.Namespace}.__Groups.g.cs", source);
                    }
                }
            }
        );

        // Command files (.dql) compile to ISession write-command extension methods carrying build-time SQL
        // (002 fork, FR-002). Same files as queries; the command parser extracts `command` blocks.
        var commands = context
            .AdditionalTextsProvider.Where(static text =>
                text.Path.EndsWith(".goql", StringComparison.Ordinal)
            )
            .Select(
                static (text, cancellationToken) =>
                    new DslFile(
                        text.Path,
                        text.GetText(cancellationToken)?.ToString() ?? string.Empty
                    )
            )
            .WithTrackingName(TrackingNames.LoadCommandFiles)
            .Select(static (file, _) => BuildCommands(file))
            .WithTrackingName(TrackingNames.ParseCommands);

        context.RegisterSourceOutput(
            commands.Combine(schemas.Collect()).Combine(config),
            static (productionContext, pair) =>
            {
                var ((commandFile, allSchemas), generatorConfig) = pair;

                foreach (var diagnostic in commandFile.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (!commandFile.IsValid || commandFile.Commands.Count == 0)
                {
                    return;
                }

                var @namespace = Naming.ComputeNamespace(
                    generatorConfig.RootNamespace,
                    generatorConfig.ProjectDir,
                    commandFile.FilePath,
                    commandFile.ModuleName
                );

                var entities = new EntityCatalog(allSchemas, generatorConfig, @namespace);

                var (source, diagnostics) = CommandEmitter.Emit(
                    @namespace,
                    commandFile,
                    entities,
                    generatorConfig.Naming
                );

                foreach (var diagnostic in diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                if (source is not null)
                {
                    var className = Naming.ToPascalCase(commandFile.ModuleName) + "Commands";
                    var fileName = System.IO.Path.GetFileNameWithoutExtension(commandFile.FilePath);
                    productionContext.AddSource(
                        $"{@namespace}.{className}.{fileName}.commands.g.cs",
                        source
                    );
                }
            }
        );
    }

    private static SchemaModel BuildSchema(DslFile file, NamingConvention convention)
    {
        var parse = SchemaParser.Parse(file.Path, file.Text);
        var diagnostics = new List<DiagnosticInfo>(parse.Diagnostics);
        diagnostics.AddRange(SchemaValidator.Validate(parse.Entities, convention));

        return new SchemaModel(
            parse.ModuleName,
            file.Path,
            new EquatableArray<EntityModel>([.. parse.Entities]),
            new EquatableArray<DiagnosticInfo>([.. diagnostics]),
            parse.ModuleSchema
        );
    }

    // 003: one unified pass per .dql produces both reads and writes; we project to QueryFile/CommandFile so
    // the existing emitters are reused. Diagnostics are carried on the query side only (and not duplicated on
    // the command side) so each parse diagnostic is reported exactly once.
    private static QueryFile BuildQueries(DslFile file)
    {
        var parse = UnitParser.Parse(file.Path, file.Text);
        return new QueryFile(
            parse.ModuleName,
            file.Path,
            new EquatableArray<QueryModel>([.. parse.Queries]),
            new EquatableArray<DiagnosticInfo>([.. parse.Diagnostics])
        );
    }

    private static UnitDeclarations BuildDeclarations(DslFile file) =>
        UnitDeclarations.Of(file.Path, UnitParser.Parse(file.Path, file.Text));

    // A condition that does not parse is missing from its command, so a file with a syntax error emits no
    // command: a `delete` would lose its filter.
    private static CommandFile BuildCommands(DslFile file)
    {
        var parse = UnitParser.Parse(file.Path, file.Text);
        var commands = parse.Diagnostics.Count == 0 ? parse.Commands : [];

        return new CommandFile(
            parse.ModuleName,
            file.Path,
            new EquatableArray<CommandModel>([.. commands]),
            new EquatableArray<DiagnosticInfo>(System.Array.Empty<DiagnosticInfo>())
        );
    }
}

/// <summary>An equatable model of one loaded GoodbQL file (path + content).</summary>
/// <param name="Path">The file path.</param>
/// <param name="Text">The file contents.</param>
internal readonly record struct DslFile(string Path, string Text);

/// <summary>Equatable build configuration projected from analyzer config options (FR-046/FR-053).</summary>
/// <param name="RootNamespace">The consuming project's root namespace, if known.</param>
/// <param name="ProjectDir">The consuming project's directory, if known.</param>
/// <param name="Naming">The project-level database naming convention (default snake_case).</param>
internal readonly record struct GeneratorConfig(
    string? RootNamespace,
    string? ProjectDir,
    NamingConvention Naming
);

/// <summary>Stable pipeline step names used by cacheability tests (research §8).</summary>
internal static class TrackingNames
{
    /// <summary>The step that loads GoodbQL files from additional texts.</summary>
    public const string LoadDslFiles = "LoadDslFiles";

    /// <summary>The step that parses + validates a schema file.</summary>
    public const string ParseSchema = "ParseSchema";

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

    /// <summary>The step that gathers what the declarations and name rules of groups depend on.</summary>
    public const string GroupInputs = "GroupInputs";

    /// <summary>The step that loads GoodbQL command files from additional texts.</summary>
    public const string LoadCommandFiles = "LoadCommandFiles";

    /// <summary>The step that parses a command file.</summary>
    public const string ParseCommands = "ParseCommands";

    /// <summary>The step that projects build configuration (root namespace, project dir).</summary>
    public const string Config = "Config";
}
