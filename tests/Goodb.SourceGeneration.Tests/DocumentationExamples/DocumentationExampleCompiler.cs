using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

/// <summary>
/// Compiles a single parsed documentation example through <see cref="GoodbGenerator"/> and, for GoodbQL
/// examples, validates the generated C# compilation from the same generator run.
/// </summary>
internal static partial class DocumentationExampleCompiler
{
    private const string DefaultModule = "app";

    public static IReadOnlyList<string> Compile(DocumentationExample example) =>
        example.Kind == DocumentationExampleKind.Goql ? CompileGoql(example) : CompileGoml(example);

    private static List<string> CompileGoql(DocumentationExample example)
    {
        var problems = new List<string>();

        if (example.Snippets.Any(x => x.Kind == SnippetKind.Goml))
        {
            problems.Add(
                $"{example.Page}:{example.Line}: a goql block cannot depend on goml declarations."
            );

            return problems;
        }

        var visibleCode = ApplyWrap(example.Code, example.Wrap);
        var goqlSnippets = example.Snippets.Where(x => x.Kind == SnippetKind.Goql).ToList();
        var inferredModule = InferModule(visibleCode, goqlSnippets);
        var files = new List<AdditionalText>(goqlSnippets.Count + 1);

        for (var i = 0; i < goqlSnippets.Count; i++)
        {
            var snippet = goqlSnippets[i];
            var path = snippet.FilePath ?? $"schema/context_{i + 1}.goql";
            var text = EnsureModuleHeader(snippet.Content, inferredModule);
            files.Add(new TestAdditionalText(NormalizePath(path), text));
        }

        var exampleText = EnsureModuleHeader(visibleCode, inferredModule);
        files.Add(new TestAdditionalText(NormalizePath("schema/example.goql"), exampleText));

        var properties = BuildProperties(example.Properties);

        var csharp = string.Join(
            "\n\n",
            example.Snippets.Where(x => x.Kind == SnippetKind.CSharp).Select(x => x.Content)
        );

        var (generatorDiagnostics, outputCompilation) = RunGeneratorWithCompilation(
            files,
            properties,
            csharp
        );

        CollectDiagnostics(example, generatorDiagnostics, problems);

        if (problems.Count > 0)
        {
            return problems;
        }

        var csharpErrors = outputCompilation
            .GetDiagnostics()
            .Where(x => x.Severity == DiagnosticSeverity.Error);

        foreach (var error in csharpErrors)
        {
            problems.Add($"{example.Page}:{example.Line}: C# {FormatDiagnostic(error)}");
        }

        return problems;
    }

    private static List<string> CompileGoml(DocumentationExample example)
    {
        var problems = new List<string>();

        if (example.Snippets.Any(x => x.Kind != SnippetKind.Goml))
        {
            problems.Add(
                $"{example.Page}:{example.Line}: a goml block can only depend on goml declarations."
            );

            return problems;
        }

        var visibleCode = ApplyWrap(example.Code, example.Wrap);
        var files = new List<AdditionalText>(example.Snippets.Count + 2);
        var migrations = new List<(string Name, string Content)>(example.Snippets.Count + 1);

        for (var i = 0; i < example.Snippets.Count; i++)
        {
            var step = i + 1;
            var name = $"setup_{step}";
            var content = example.Snippets[i].Content;
            files.Add(new TestAdditionalText(MigrationPath(step, name), content));
            migrations.Add((name, content));
        }

        var finalStep = example.Snippets.Count + 1;
        const string exampleName = "example";
        files.Add(new TestAdditionalText(MigrationPath(finalStep, exampleName), visibleCode));
        migrations.Add((exampleName, visibleCode));

        var properties = BuildProperties(example.Properties);

        var naming = properties.GetValueOrDefault(
            "build_property.GoodbNamingConvention",
            "snake_case"
        );

        var lockText = SynthesizeLock(migrations, naming);
        files.Add(new TestAdditionalText(NormalizePath("migrations/migrations.lock"), lockText));

        var diagnostics = RunMigrationChecks(files, properties);
        CollectDiagnostics(example, diagnostics, problems);

        return problems;
    }

    private static (
        ImmutableArray<Diagnostic> GeneratorDiagnostics,
        Compilation OutputCompilation
    ) RunGeneratorWithCompilation(
        IReadOnlyList<AdditionalText> files,
        Dictionary<string, string> properties,
        string csharp
    )
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);

        var syntaxTrees =
            csharp.Length > 0
                ? new[] { CSharpSyntaxTree.ParseText(csharp, parseOptions) }
                : Array.Empty<SyntaxTree>();

        var compilation = CSharpCompilation.Create(
            "DocumentationExample",
            syntaxTrees,
            GeneratedCodeCompilation.References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var driver = CSharpGeneratorDriver.Create(
            generators: [new GoodbGenerator().AsSourceGenerator()],
            additionalTexts: files,
            parseOptions: parseOptions,
            optionsProvider: new TestOptionsProvider(properties)
        );

        driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var outputCompilation,
            out var generatorDiagnostics
        );

        return (generatorDiagnostics, outputCompilation);
    }

    private static ImmutableArray<Diagnostic> RunMigrationChecks(
        IReadOnlyList<AdditionalText> files,
        Dictionary<string, string> properties
    )
    {
        var compilation = CSharpCompilation.Create("DocumentationMigrationExample");

        var driver =
            properties.Count > 0
                ? GeneratorTestHarness.CreateUntrackedDriver(properties, [.. files])
                : GeneratorTestHarness.CreateUntrackedDriver([.. files]);

        return driver.RunGenerators(compilation).GetRunResult().Diagnostics;
    }

    private static string ApplyWrap(string code, WrapTemplate? wrap) =>
        wrap is { } template ? template.Apply(code) : code;

    private static string InferModule(string visibleCode, IReadOnlyList<ExampleSnippet> snippets)
    {
        if (TryFindModule(visibleCode) is { } visibleModule)
        {
            return visibleModule;
        }

        foreach (var snippet in snippets)
        {
            if (TryFindModule(snippet.Content) is { } snippetModule)
            {
                return snippetModule;
            }
        }

        return DefaultModule;
    }

    private static string? TryFindModule(string text)
    {
        var match = ModuleHeader().Match(text);

        return match.Success ? match.Groups[1].Value : null;
    }

    private static string EnsureModuleHeader(string text, string moduleName) =>
        ModuleHeader().IsMatch(text) ? text : $"module {moduleName}\n\n{text}";

    private static Dictionary<string, string> BuildProperties(
        IReadOnlyDictionary<string, string> properties
    )
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, value) in properties)
        {
            var fullKey = key.StartsWith("build_property.", StringComparison.Ordinal)
                ? key
                : $"build_property.{(key == "GoodbDatabases" ? "_" : "")}{key}";

            result[fullKey] = value;
        }

        return result;
    }

    private static string MigrationPath(int number, string name) =>
        NormalizePath(
            $"migrations/{number.ToString("D4", CultureInfo.InvariantCulture)}_{name}.goml"
        );

    private static string SynthesizeLock(
        IReadOnlyList<(string Name, string Content)> migrations,
        string naming
    )
    {
        var lines = new List<string> { $"goodb-migrations 1 naming={naming}" };

        foreach (var (name, content) in migrations)
        {
            var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
            var hash = Sha256Hex(normalized);
            lines.Add($"{name} sha256:{hash} 1");
        }

        return string.Join("\n", lines) + "\n";
    }

    private static string Sha256Hex(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));

        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string NormalizePath(string path) =>
        path.StartsWith('/') ? path : $"/work/DocsExample/{path}";

    private static void CollectDiagnostics(
        DocumentationExample example,
        ImmutableArray<Diagnostic> diagnostics,
        List<string> problems
    )
    {
        var seenAllowed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var diagnostic in diagnostics)
        {
            if (IsAllowedWarning(diagnostic, example.AllowedWarnings))
            {
                seenAllowed.Add(diagnostic.Id);
                continue;
            }

            problems.Add($"{example.Page}:{example.Line}: {FormatDiagnostic(diagnostic)}");
        }

        foreach (var unused in example.AllowedWarnings.Where(id => !seenAllowed.Contains(id)))
        {
            problems.Add(
                $"{example.Page}:{example.Line}: allowed warning '{unused}' was not emitted."
            );
        }
    }

    private static bool IsAllowedWarning(Diagnostic diagnostic, IReadOnlySet<string> allowed) =>
        diagnostic.Severity == DiagnosticSeverity.Warning && allowed.Contains(diagnostic.Id);

    private static string FormatDiagnostic(Diagnostic diagnostic) =>
        $"{diagnostic.Id}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    [GeneratedRegex(@"^\s*module\s+([A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.Multiline)]
    private static partial Regex ModuleHeader();
}
