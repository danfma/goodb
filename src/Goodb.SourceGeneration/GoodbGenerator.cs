using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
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

        var schemas = context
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
            .Select(static (file, _) => BuildSchema(file))
            .WithTrackingName(TrackingNames.ParseSchema);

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

                // FR-020: a single ref → a `<ref>_id` FK column typed as the target entity's primary key. Map
                // each entity name to its PK GoodbQL type so the binding emitter can type those columns; the
                // per-dialect renderer maps the GoodbQL type to the engine's SQL type (005 D6).
                var refPkDslTypes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var e in schema.Entities)
                {
                    var pk = System.Linq.Enumerable.FirstOrDefault(e.Properties, p => p.IsPrimary);
                    if (pk is not null)
                    {
                        refPkDslTypes[e.Name] = pk.DslType;
                    }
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
                        var collision in NameResolution.FindColumnCollisions(
                            entity,
                            generatorConfig.Naming
                        )
                    )
                    {
                        productionContext.ReportDiagnostic(collision.ToDiagnostic());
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
                            refPkDslTypes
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

                var refPkDslTypes = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var schema in allSchemas)
                {
                    if (!schema.IsValid)
                    {
                        continue;
                    }

                    foreach (var e in schema.Entities)
                    {
                        var pk = e.Properties.FirstOrDefault(p => p.IsPrimary);
                        if (pk is not null)
                        {
                            refPkDslTypes[e.Name] = pk.DslType;
                        }
                    }
                }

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
                                refPkDslTypes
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

                // Map each entity to its model + the database schema (module) it belongs to, so query SQL
                // can schema-qualify the table (FR-045).
                var entities = new Dictionary<string, (EntityModel Entity, string Schema)>(
                    StringComparer.Ordinal
                );
                foreach (var schema in allSchemas)
                {
                    var schemaName = NamingConventions.Resolve(
                        schema.ModuleName,
                        null,
                        generatorConfig.Naming
                    );
                    foreach (var entity in schema.Entities)
                    {
                        entities[entity.Name] = (entity, schemaName);
                    }
                }

                var @namespace = Naming.ComputeNamespace(
                    generatorConfig.RootNamespace,
                    generatorConfig.ProjectDir,
                    queryFile.FilePath,
                    queryFile.ModuleName
                );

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

                var entities = new Dictionary<string, (EntityModel Entity, string Schema)>(
                    StringComparer.Ordinal
                );
                foreach (var schema in allSchemas)
                {
                    var schemaName = NamingConventions.Resolve(
                        schema.ModuleName,
                        null,
                        generatorConfig.Naming
                    );
                    foreach (var entity in schema.Entities)
                    {
                        entities[entity.Name] = (entity, schemaName);
                    }
                }

                var @namespace = Naming.ComputeNamespace(
                    generatorConfig.RootNamespace,
                    generatorConfig.ProjectDir,
                    commandFile.FilePath,
                    commandFile.ModuleName
                );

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

    private static SchemaModel BuildSchema(DslFile file)
    {
        var parse = SchemaParser.Parse(file.Path, file.Text);
        var diagnostics = new List<DiagnosticInfo>(parse.Diagnostics);
        diagnostics.AddRange(SchemaValidator.Validate(parse.Entities));

        return new SchemaModel(
            parse.ModuleName,
            file.Path,
            new EquatableArray<EntityModel>([.. parse.Entities]),
            new EquatableArray<DiagnosticInfo>([.. diagnostics])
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

    /// <summary>The step that loads GoodbQL query files from additional texts.</summary>
    public const string LoadQueryFiles = "LoadQueryFiles";

    /// <summary>The step that parses a query file.</summary>
    public const string ParseQueries = "ParseQueries";

    /// <summary>The step that loads GoodbQL command files from additional texts.</summary>
    public const string LoadCommandFiles = "LoadCommandFiles";

    /// <summary>The step that parses a command file.</summary>
    public const string ParseCommands = "ParseCommands";

    /// <summary>The step that projects build configuration (root namespace, project dir).</summary>
    public const string Config = "Config";
}
