using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using VerifyTests;

namespace Goodb.SourceGeneration.Tests;

// Shared harness for generator tests: Verify init (for US1+ snapshot tests) + driver helpers.
internal static class GeneratorTestHarness
{
    [ModuleInitializer]
    public static void Initialize() => VerifySourceGenerators.Initialize();

    public static GeneratorDriver CreateDriver(params AdditionalText[] additionalTexts) =>
        CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            optionsProvider: new TestOptionsProvider([]),
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true
            )
        );

    // For a run over many files, as a build does it: the record of the steps, which only the tests of the cache read,
    // has every path between the files, and grows with the power of their number.
    public static GeneratorDriver CreateUntrackedDriver(params AdditionalText[] additionalTexts) =>
        CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            optionsProvider: new TestOptionsProvider([])
        );

    // The same for a run over many files with global build properties.
    public static GeneratorDriver CreateUntrackedDriver(
        System.Collections.Generic.Dictionary<string, string> globalOptions,
        params AdditionalText[] additionalTexts
    ) =>
        CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            optionsProvider: new TestOptionsProvider(globalOptions)
        );

    // Variant that supplies global build properties (e.g. build_property.GoodbNamingConvention).
    public static GeneratorDriver CreateDriver(
        System.Collections.Generic.Dictionary<string, string> globalOptions,
        params AdditionalText[] additionalTexts
    ) => CreateDriver(new TestOptionsProvider(globalOptions), additionalTexts);

    // Variant that also supplies the metadata of the files.
    public static GeneratorDriver CreateDriver(
        TestOptionsProvider options,
        AdditionalText[] additionalTexts
    ) =>
        CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            parseOptions: null,
            optionsProvider: options,
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true
            )
        );
}

// Supplies analyzer-config options to the generator under test: the build properties, and the metadata of the files
// by their path.
internal sealed class TestOptionsProvider(
    System.Collections.Generic.Dictionary<string, string> global,
    System.Collections.Generic.Dictionary<
        string,
        System.Collections.Generic.Dictionary<string, string>
    >? files = null
) : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider
{
    /// <summary>The list of databases, as the build hands it over: with '|' between them.</summary>
    public const string Databases = "build_property._GoodbDatabases";

    private const string FormerDatabase = "build_property.GoodbDatabase";

    public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GlobalOptions { get; } =
        new TestOptions(WithDatabases(global));

    public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(
        SyntaxTree tree
    ) => TestOptions.Empty;

    public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(
        AdditionalText textFile
    ) =>
        files?.GetValueOrDefault(textFile.Path) is { } metadata
            ? new TestOptions(metadata)
            : TestOptions.Empty;

    // Every project has to say its databases (095). A test that says none is of one that runs on both.
    private static System.Collections.Generic.Dictionary<string, string> WithDatabases(
        System.Collections.Generic.Dictionary<string, string> said
    ) =>
        said.ContainsKey(Databases) || said.ContainsKey(FormerDatabase)
            ? said
            : new(said, said.Comparer) { [Databases] = "PostgreSql|Sqlite" };
}

internal sealed class TestOptions(System.Collections.Generic.Dictionary<string, string> values)
    : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions
{
    public static readonly TestOptions Empty = new([]);

    public override bool TryGetValue(
        string key,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value
    ) => values.TryGetValue(key, out value);
}

// In-memory AdditionalText for feeding GoodbQL files to the generator under test.
internal sealed class TestAdditionalText(string path, string text) : AdditionalText
{
    private readonly SourceText _text = SourceText.From(text);

    public override string Path { get; } = path;

    public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
}
