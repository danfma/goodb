using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Goodb.SourceGeneration.Tests.DocumentationExamples;

/// <summary>
/// Compiles a single parsed documentation example through <see cref="GoodbGenerator"/> and, for GoodbQL
/// examples, also compiles the generated C# alongside any user types declared for the example.
/// </summary>
internal static partial class DocumentationExampleCompiler
{
    private const string DefaultModule = "app";

    public static IReadOnlyList<string> Compile(DocumentationExample example) =>
        example.Kind == DocumentationExampleKind.Goql ? CompileGoql(example) : CompileGoml(example);

    private static List<string> CompileGoql(DocumentationExample example)
    {
        var problems = new List<string>();
        var gomlSnippets = example.Snippets.Where(x => x.Kind == SnippetKind.Goml).ToList();

        if (gomlSnippets.Count > 0)
        {
            problems.Add(
                $"{example.Page}:{example.Line}: a goql block cannot depend on goml declarations."
            );

            return problems;
        }

        var visibleCode = ApplyWrap(example.Code, example.WrapTemplate);
        var goqlSnippets = example.Snippets.Where(x => x.Kind == SnippetKind.Goql).ToList();
        var inferredModule = InferModule(visibleCode, goqlSnippets);
        var files = new List<AdditionalText>();
        var contextIndex = 0;

        foreach (var snippet in goqlSnippets)
        {
            contextIndex += 1;
            var path = snippet.FilePath ?? $"schema/context_{contextIndex}.goql";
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

        var generatorDiagnostics = RunGenerator(files, properties, csharp);
        CollectDiagnostics(example, generatorDiagnostics, problems);

        if (problems.Count > 0)
        {
            return problems;
        }

        var csharpErrors = GeneratedCodeCompilation.Errors(files, csharp, properties);

        foreach (var error in csharpErrors)
        {
            problems.Add($"{example.Page}:{example.Line}: C# {FormatDiagnostic(error)}");
        }

        return problems;
    }

    private static List<string> CompileGoml(DocumentationExample example)
    {
        var problems = new List<string>();
        var invalidSnippets = example.Snippets.Where(x => x.Kind != SnippetKind.Goml).ToList();

        if (invalidSnippets.Count > 0)
        {
            problems.Add(
                $"{example.Page}:{example.Line}: a goml block can only depend on goml declarations."
            );

            return problems;
        }

        var visibleCode = ApplyWrap(example.Code, example.WrapTemplate);
        var files = new List<AdditionalText>();
        var migrations = new List<(string Name, string Content)>();
        var step = 0;

        foreach (var snippet in example.Snippets)
        {
            step += 1;
            var name = $"setup_{step}";
            var path = MigrationPath(step, name);
            files.Add(new TestAdditionalText(path, snippet.Content));
            migrations.Add((name, snippet.Content));
        }

        step += 1;
        var exampleName = "example";
        var examplePath = MigrationPath(step, exampleName);
        files.Add(new TestAdditionalText(examplePath, visibleCode));
        migrations.Add((exampleName, visibleCode));

        var naming = example.Properties.GetValueOrDefault("GoodbNamingConvention", "snake_case");
        var lockText = SynthesizeLock(migrations, naming);
        files.Add(new TestAdditionalText(NormalizePath("migrations/migrations.lock"), lockText));

        var properties = BuildProperties(example.Properties);
        var diagnostics = RunGenerator(files, properties, csharp: string.Empty);
        CollectDiagnostics(example, diagnostics, problems);

        return problems;
    }

    private static IReadOnlyList<Diagnostic> RunGenerator(
        IReadOnlyList<AdditionalText> files,
        Dictionary<string, string> properties,
        string csharp
    )
    {
        var trees =
            csharp.Length > 0
                ? new[] { CSharpSyntaxTree.ParseText(csharp) }
                : Array.Empty<SyntaxTree>();

        var compilation = CSharpCompilation.Create("DocumentationExample", trees);

        var driver =
            properties.Count > 0
                ? GeneratorTestHarness.CreateUntrackedDriver(properties, [.. files])
                : GeneratorTestHarness.CreateUntrackedDriver([.. files]);

        return [.. driver.RunGenerators(compilation).GetRunResult().Diagnostics];
    }

    private static string ApplyWrap(string code, string? wrapTemplate) =>
        wrapTemplate is null
            ? code
            : wrapTemplate.Replace(
                DocumentationExampleParser.BlockPlaceholder,
                code.TrimEnd('\n'),
                StringComparison.Ordinal
            );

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
        ModuleHeader().IsMatch(text) ? text : $"module {moduleName};\n\n{text}";

    private static Dictionary<string, string> BuildProperties(
        IReadOnlyDictionary<string, string> properties
    )
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, value) in properties)
        {
            var fullKey = key.StartsWith("build_property.", StringComparison.Ordinal)
                ? key
                : $"build_property.{key}";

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
        IReadOnlyList<Diagnostic> diagnostics,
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
