using System.Reflection;
using System.Runtime.Loader;
using Goodb.Abstractions.Providers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// The schema of another project of the repository, compiled with the real generator and loaded beside a Goodb of its
/// own, so that its bindings are the only ones that its <c>EnsureCreatedAsync</c> knows: two projects may declare one
/// table each their way.
/// </summary>
internal sealed class CompiledProject
{
    // The generated units are extension blocks, of C# 14.
    private static readonly CSharpParseOptions Language = new(LanguageVersion.Preview);

    private readonly GoodbContext _context;

    private readonly Assembly _assembly;

    private CompiledProject(GoodbContext context, Assembly assembly)
    {
        _context = context;
        _assembly = assembly;
    }

    public static CompiledProject Compile(string project)
    {
        var context = new GoodbContext();

        return new CompiledProject(context, context.LoadFromStream(Emit(project)));
    }

    /// <summary>The statements of the generated bindings, each kind apart.</summary>
    public (
        IReadOnlyList<string> Schemas,
        IReadOnlyList<string> Tables,
        IReadOnlyList<string> ForeignKeys
    ) Statements(DialectId dialect)
    {
        var bindings = _assembly
            .GetTypes()
            .Where(x => x.Name.EndsWith("Binding", StringComparison.Ordinal) && x.IsClass)
            .Select(x => (Type: x, Instance: Activator.CreateInstance(x, nonPublic: true)!))
            .ToList();

        List<string> Of(string method) =>
            [
                .. bindings
                    .Select(x =>
                        (string)x.Type.GetMethod(method)!.Invoke(x.Instance, [Isolated(dialect)])!
                    )
                    .Where(x => x.Length > 0),
            ];

        return (
            [.. Of("CreateSchemaSql").Distinct()],
            Of("CreateTableSql"),
            Of("AddForeignKeysSql")
        );
    }

    /// <summary><c>GoodbPostgres.EnsureCreatedAsync</c> or <c>GoodbSqlite.EnsureCreatedAsync</c>.</summary>
    public async Task EnsureCreatedAsync(DialectId dialect, string connectionString)
    {
        // The module initializers register the bindings before the first of their code runs.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(
            _assembly.ManifestModule.ModuleHandle
        );

        var provider = dialect == DialectId.PostgreSql ? "PostgreSql" : "Sqlite";
        var type = dialect == DialectId.PostgreSql ? "GoodbPostgres" : "GoodbSqlite";

        var ensureCreated = _context
            .LoadFromAssemblyName(new AssemblyName($"Goodb.Provider.{provider}"))
            .GetType($"Goodb.Provider.{provider}.{type}", throwOnError: true)!
            .GetMethod("EnsureCreatedAsync", [typeof(string), typeof(CancellationToken)])!;

        await (ValueTask)ensureCreated.Invoke(null, [connectionString, CancellationToken.None])!;
    }

    // The enum of the Goodb that the project is loaded beside.
    private object Isolated(DialectId dialect) =>
        Enum.ToObject(
            _context
                .LoadFromAssemblyName(new AssemblyName("Goodb.Abstractions"))
                .GetType(typeof(DialectId).FullName!, throwOnError: true)!,
            (int)dialect
        );

    private static MemoryStream Emit(string project)
    {
        var files = RepositorySchemas
            .FilesOf(project)
            .Select(x => (AdditionalText)new SchemaFile(Path.Combine(RepositorySchemas.Root, x)))
            .ToList();

        var platform = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;

        var compilation = CSharpCompilation.Create(
            "Compiled." + Path.GetFileName(project),
            ConvertersOf(project),
            platform.Split(Path.PathSeparator).Select(x => MetadataReference.CreateFromFile(x)),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );

        CSharpGeneratorDriver
            .Create(
                [new Goodb.SourceGeneration.GoodbGenerator().AsSourceGenerator()],
                parseOptions: Language
            )
            .AddAdditionalTexts([.. files])
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);

        // The units are left out: only the schema is compared, and the Roslyn of the tests, older than the one that
        // builds them, cannot emit the extension blocks that they are.
        var bindingsOnly = generated.RemoveSyntaxTrees(
            generated.SyntaxTrees.Where(x =>
                x.GetRoot().DescendantTokens().Any(t => t.ValueText == "extension")
            )
        );

        var assembly = new MemoryStream();
        var result = bindingsOnly.Emit(assembly);

        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"'{project}' does not compile: {string.Join('\n', result.Diagnostics)}"
            );
        }

        assembly.Position = 0;

        return assembly;
    }

    // The bindings of a schema with types of the user call the converters, which the project declares (045).
    private static IReadOnlyList<SyntaxTree> ConvertersOf(string project)
    {
        var converters = Directory
            .EnumerateFiles(Path.Combine(RepositorySchemas.Root, project), "*.cs")
            .Select(File.ReadAllText)
            .Where(x => x.Contains(": IDatabaseConverter<", StringComparison.Ordinal))
            .Select(x => CSharpSyntaxTree.ParseText(x, Language))
            .ToList();

        return converters.Count == 0
            ? []
            : [CSharpSyntaxTree.ParseText("global using System;", Language), .. converters];
    }

    // Loads the assemblies of Goodb again, with what they keep in static fields; all else is shared with the tests.
    private sealed class GoodbContext : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name!.StartsWith("Goodb.", StringComparison.Ordinal)
                ? LoadFromAssemblyPath(
                    Path.Combine(AppContext.BaseDirectory, assemblyName.Name + ".dll")
                )
                : null;
    }

    private sealed class SchemaFile(string path) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(File.ReadAllText(path));
    }
}
