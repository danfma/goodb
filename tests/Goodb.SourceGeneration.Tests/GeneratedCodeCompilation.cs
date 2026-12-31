using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Compiles what the generator emits, together with user code, and returns the C# errors.</summary>
internal static class GeneratedCodeCompilation
{
    // Each reference holds the metadata of its assembly in native memory until it is collected, which the collector
    // does not feel: read again by every test, they took gigabytes.
    public static readonly IReadOnlyList<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(x => MetadataReference.CreateFromFile(x)),
    ];

    /// <summary>
    /// The types of the user that the examples of diagnostics name with <c>@csharp</c>. A new example that names another
    /// needs it here, as its project would not compile without one.
    /// </summary>
    public static readonly string TypesOfTheExamples = string.Join(
        "\n",
        new (string Name, string Held)[]
        {
            ("Address", "string"),
            ("Email", "string"),
            ("Other", "string"),
            ("PageSize", "int"),
            ("Size", "int"),
            ("Tag", "string"),
        }.Select(x =>
            $$"""
            namespace Domain
            {
                public readonly record struct {{x.Name}}({{x.Held}} Value)
                    : Goodb.Abstractions.Mapping.IDatabaseConverter<{{x.Name}}, {{x.Held}}>
                {
                    public static {{x.Name}} FromDatabase({{x.Held}} value) => new(value);

                    public static {{x.Held}} ToDatabase({{x.Name}} value) => value.Value;
                }
            }
            """
        )
    );

    public static IReadOnlyList<Diagnostic> Errors(string goql, string userCode) =>
        Errors([goql], userCode);

    /// <summary>The same, with the warnings named counted as errors.</summary>
    public static IReadOnlyList<Diagnostic> Errors(
        string goql,
        string userCode,
        params string[] warnings
    ) => Errors([new TestAdditionalText("schema/app0.goql", goql)], userCode, warnings);

    /// <summary>The same, for units split over several files of one folder.</summary>
    public static IReadOnlyList<Diagnostic> Errors(
        IReadOnlyList<string> files,
        string userCode,
        string folder = "schema"
    ) =>
        Errors(
            [.. files.Select((x, i) => new TestAdditionalText($"{folder}/app{i}.goql", x))],
            userCode
        );

    /// <summary>The same, in a project with the build properties given.</summary>
    public static IReadOnlyList<Diagnostic> Errors(
        IReadOnlyList<AdditionalText> files,
        string userCode,
        Dictionary<string, string> properties,
        IReadOnlyList<string>? warnings = null
    ) => Errors(files, userCode, warnings, new TestOptionsProvider(properties));

    /// <summary>The same, for files of any path.</summary>
    public static IReadOnlyList<Diagnostic> Errors(
        IReadOnlyList<AdditionalText> files,
        string userCode,
        IReadOnlyList<string>? warnings = null
    ) => Errors(files, userCode, warnings, properties: null);

    /// <summary>The same, in a project that hands the generator the options given.</summary>
    public static IReadOnlyList<Diagnostic> Errors(
        IReadOnlyList<AdditionalText> files,
        string userCode,
        AnalyzerConfigOptionsProvider options
    ) => Errors(files, userCode, warnings: null, options);

    private static IReadOnlyList<Diagnostic> Errors(
        IReadOnlyList<AdditionalText> files,
        string userCode,
        IReadOnlyList<string>? warnings,
        AnalyzerConfigOptionsProvider? properties
    )
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        var compilation = CSharpCompilation.Create(
            "Generated",
            [CSharpSyntaxTree.ParseText(userCode, parseOptions)],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                specificDiagnosticOptions: (warnings ?? []).Select(x =>
                    KeyValuePair.Create(x, ReportDiagnostic.Error)
                )
            )
        );

        CSharpGeneratorDriver
            .Create(
                generators: [new GoodbGenerator().AsSourceGenerator()],
                additionalTexts: files,
                parseOptions: parseOptions,
                optionsProvider: properties ?? new TestOptionsProvider([])
            )
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        return [.. output.GetDiagnostics().Where(x => x.Severity == DiagnosticSeverity.Error)];
    }
}
