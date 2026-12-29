using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Proves that every diagnostic example under <c>docs/diagnostics/examples/</c> emits its diagnostic
/// and that its fix compiles cleanly, and that no new ORM descriptor is added without an example.
/// </summary>
public sealed partial class DiagnosticExamplesTests
{
    private static readonly string ExamplesFolder = Path.Combine(
        RepositoryRoot.Folder,
        "docs/diagnostics/examples"
    );

    private static readonly string MissingListPath = Path.Combine(
        RepositoryRoot.Folder,
        "docs/diagnostics/missing-examples.txt"
    );

    [Test]
    public async Task Roslyn_diagnostics_carry_help_link_uri()
    {
        var file = new TestAdditionalText(
            "schema/app.goql",
            "module app;\nentity User { id: Uuid @primary; name: string; }\n"
        );

        var diagnostics = GeneratorTestHarness
            .CreateUntrackedDriver(file)
            .RunGenerators(CSharpCompilation.Create("HelpLinks"))
            .GetRunResult()
            .Diagnostics;

        var orm003 = diagnostics.Single(x => x.Id == "ORM003");

        await Assert
            .That(orm003.Descriptor.HelpLinkUri)
            .IsEqualTo(
                $"{Goodb.SourceGeneration.Diagnostics.DiagnosticDescriptor.HelpLinkBase}ORM003"
            );
    }

    [Test]
    public async Task Every_orm_descriptor_is_covered_by_examples_or_missing_list()
    {
        var declared = DeclaredOrmIds();
        var examples = ExampleIds();
        var missing = MissingIds();

        var uncovered = declared
            .Except(examples)
            .Except(missing)
            .Order(StringComparer.Ordinal)
            .ToList();

        var staleMissing = missing.Intersect(examples).Order(StringComparer.Ordinal).ToList();
        var unknownExamples = examples.Except(declared).Order(StringComparer.Ordinal).ToList();
        var unknownMissing = missing.Except(declared).Order(StringComparer.Ordinal).ToList();

        var problems = new List<string>();

        if (uncovered.Count > 0)
        {
            problems.Add($"Descriptors without an example: {string.Join(", ", uncovered)}");
        }

        if (staleMissing.Count > 0)
        {
            problems.Add(
                $"IDs in missing-examples.txt that already have examples: {string.Join(", ", staleMissing)}"
            );
        }

        if (unknownExamples.Count > 0)
        {
            problems.Add(
                $"Example files for unknown descriptors: {string.Join(", ", unknownExamples)}"
            );
        }

        if (unknownMissing.Count > 0)
        {
            problems.Add(
                $"Unknown IDs in missing-examples.txt: {string.Join(", ", unknownMissing)}"
            );
        }

        await Assert.That(string.Join("\n", problems)).IsEqualTo("");
    }

    [Test]
    public async Task Every_diagnostic_example_produces_its_diagnostic_and_fix_compiles_cleanly()
    {
        var files = Directory
            .GetFiles(ExamplesFolder, "ORM*.md")
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(files.Count).IsGreaterThanOrEqualTo(100);

        var failures = new List<string>();

        foreach (var filePath in files)
        {
            VerifyExample(filePath, failures);
        }

        if (failures.Count > 0)
        {
            Assert.Fail(
                $"{failures.Count} diagnostic example failure(s):\n{string.Join("\n", failures)}"
            );
        }
    }

    private static void VerifyExample(string filePath, List<string> failures)
    {
        var id = Path.GetFileNameWithoutExtension(filePath);
        var parsed = ParseExampleFile(File.ReadAllText(filePath));

        if (parsed.VerifyMode is not null)
        {
            VerifyRuntimeExample(id, parsed, failures);

            return;
        }

        var exampleRun = RunSection(parsed.ExampleBlocks, parsed.ExampleSettings);

        if (!exampleRun.HasSources)
        {
            failures.Add($"{id} Example: contains no compilable goql, goml, or csharp block");
            return;
        }

        var matched = exampleRun.Diagnostics.FirstOrDefault(x => x.Id == id);

        if (matched is null)
        {
            var found = FormatDiagnostics(exampleRun.Diagnostics);
            failures.Add($"{id} Example: expected {id}, got [{found}]");
        }
        else
        {
            var expectedUri =
                $"{Goodb.SourceGeneration.Diagnostics.DiagnosticDescriptor.HelpLinkBase}{id}";

            if (matched.Descriptor.HelpLinkUri != expectedUri)
            {
                failures.Add(
                    $"{id} HelpLinkUri: expected '{expectedUri}', got '{matched.Descriptor.HelpLinkUri}'"
                );
            }
        }

        var fixRun = RunSection(parsed.FixBlocks, parsed.FixSettings);

        if (!fixRun.HasSources)
        {
            failures.Add($"{id} Fix: contains no compilable goql, goml, or csharp block");
            return;
        }

        if (fixRun.Diagnostics.Count > 0)
        {
            var found = FormatDiagnostics(fixRun.Diagnostics);
            failures.Add($"{id} Fix: expected no diagnostics, got [{found}]");
            return;
        }

        var fixCSharp = JoinCSharp(parsed.FixBlocks);

        if (fixCSharp.Length > 0)
        {
            var fixFiles = BuildAdditionalTexts(parsed.FixBlocks, parsed.FixSettings);

            var csharpErrors = GeneratedCodeCompilation.Errors(
                fixFiles,
                fixCSharp,
                BuildProperties(parsed.FixSettings)
            );

            if (csharpErrors.Count > 0)
            {
                failures.Add(
                    $"{id} Fix C#: {string.Join("; ", csharpErrors.Select(x => x.ToString()))}"
                );
            }
        }
    }

    // Runtime migration diagnostics are proved against real SQLite/PostgreSQL in
    // Goodb.Migrations.FunctionalTests (RuntimeDiagnosticExamplesUseCases).
    private static void VerifyRuntimeExample(string id, ParsedExample parsed, List<string> failures)
    {
        if (parsed.VerifyMode != "runtime")
        {
            failures.Add($"{id}: unknown verify mode '{parsed.VerifyMode}'; expected 'runtime'.");
            return;
        }

        var hasOutputBlock = parsed.ExampleBlocks.Any(x =>
            x.Language == "text"
            && x.Filename is null
            && x.Content.Contains(id, StringComparison.Ordinal)
        );

        if (!hasOutputBlock)
        {
            failures.Add(
                $"{id} Example: runtime diagnostic must include a 'text' output block containing '{id}'."
            );
        }
    }

    private static string FormatDiagnostics(IReadOnlyList<Diagnostic> diagnostics) =>
        string.Join(
            ", ",
            diagnostics.Select(x => $"{x.Id}: {x.GetMessage(CultureInfo.InvariantCulture)}")
        );

    private static SectionRun RunSection(
        IReadOnlyList<CodeFence> blocks,
        Dictionary<string, string> settings
    )
    {
        var files = BuildAdditionalTexts(blocks, settings);
        var properties = BuildProperties(settings);
        var csharp = JoinCSharp(blocks);

        if (files.Length == 0 && csharp.Length == 0)
        {
            return new SectionRun(false, []);
        }

        var trees =
            csharp.Length > 0
                ? new[] { CSharpSyntaxTree.ParseText(csharp) }
                : Array.Empty<SyntaxTree>();

        var references = BuildProviderReferences(settings);
        var compilation = CSharpCompilation.Create("DiagnosticExample", trees, references);

        var diagnostics = GeneratorTestHarness
            .CreateUntrackedDriver(properties, files)
            .RunGenerators(compilation)
            .GetRunResult()
            .Diagnostics;

        return new SectionRun(true, [.. diagnostics]);
    }

    private static AdditionalText[] BuildAdditionalTexts(
        IReadOnlyList<CodeFence> blocks,
        Dictionary<string, string> settings
    )
    {
        var useCrlf = string.Equals(
            settings.GetValueOrDefault("line_endings"),
            "crlf",
            StringComparison.OrdinalIgnoreCase
        );

        var result = new List<AdditionalText>();
        var goqlIndex = 0;
        var gomlIndex = 0;
        var hasExplicitLock = false;
        var gomlFiles = new List<(string Path, string Content)>();

        foreach (var block in blocks)
        {
            var content = useCrlf
                ? block.Content.Replace("\n", "\r\n", StringComparison.Ordinal)
                : block.Content;

            if (block.Language is "goql" or "goodbql")
            {
                goqlIndex += 1;

                var path =
                    block.Filename
                    ?? (goqlIndex == 1 ? "schema/example.goql" : $"schema/example{goqlIndex}.goql");

                result.Add(new TestAdditionalText(NormalizePath(path), content));
            }
            else if (block.Language == "goml")
            {
                gomlIndex += 1;

                var path =
                    block.Filename
                    ?? $"migrations/{gomlIndex.ToString("D4", CultureInfo.InvariantCulture)}_migration.goml";

                var normalized = NormalizePath(path);
                result.Add(new TestAdditionalText(normalized, content));
                gomlFiles.Add((normalized, content));
            }
            else if (
                block.Filename is not null
                && Path.GetFileName(block.Filename) == "migrations.lock"
            )
            {
                hasExplicitLock = true;
                result.Add(new TestAdditionalText(NormalizePath(block.Filename), content));
            }
        }

        if (gomlFiles.Count > 0 && !hasExplicitLock)
        {
            var naming = settings.GetValueOrDefault("naming", "snake_case");
            var lockContent = SynthesizeLock(gomlFiles, naming);

            if (lockContent is not null)
            {
                var folder = Path.GetDirectoryName(gomlFiles[0].Path)!.Replace('\\', '/');
                result.Add(new TestAdditionalText($"{folder}/migrations.lock", lockContent));
            }
        }

        return [.. result];
    }

    private static string? SynthesizeLock(
        IReadOnlyList<(string Path, string Content)> gomlFiles,
        string naming
    )
    {
        var lines = new List<string> { $"goodb-migrations 1 naming={naming}" };
        var seenNumbers = new HashSet<int>();

        foreach (var (path, content) in gomlFiles)
        {
            var fileName = Path.GetFileName(path);
            var match = MigrationFilePattern().Match(fileName);

            if (!match.Success)
            {
                continue;
            }

            var number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);

            if (!seenNumbers.Add(number))
            {
                continue;
            }

            var name = match.Groups[2].Value;
            var hash = Sha256Hex(content.Replace("\r\n", "\n", StringComparison.Ordinal));
            lines.Add($"{name} sha256:{hash} 1");
        }

        return lines.Count > 1 ? string.Join("\n", lines) + "\n" : null;
    }

    private static string Sha256Hex(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));

        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string NormalizePath(string path) =>
        path.StartsWith('/') ? path : $"/work/Example/{path}";

    private static (
        Dictionary<string, string> ExampleSettings,
        Dictionary<string, string> FixSettings
    ) SplitSectionSettings(Dictionary<string, string> settings)
    {
        var exampleSettings = new Dictionary<string, string>(StringComparer.Ordinal);
        var fixSettings = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, value) in settings)
        {
            if (
                !key.StartsWith("example_", StringComparison.Ordinal)
                && !key.StartsWith("fix_", StringComparison.Ordinal)
            )
            {
                exampleSettings[key] = value;
                fixSettings[key] = value;
            }
        }

        foreach (var (key, value) in settings)
        {
            if (key.StartsWith("example_", StringComparison.Ordinal))
            {
                exampleSettings[key["example_".Length..]] = value;
            }
            else if (key.StartsWith("fix_", StringComparison.Ordinal))
            {
                fixSettings[key["fix_".Length..]] = value;
            }
        }

        return (exampleSettings, fixSettings);
    }

    private static MetadataReference[] BuildProviderReferences(Dictionary<string, string> settings)
    {
        if (!settings.TryGetValue("providers", out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return
        [
            .. raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(name => CSharpCompilation.Create(name).ToMetadataReference()),
        ];
    }

    private static Dictionary<string, string> BuildProperties(Dictionary<string, string> settings)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);

        if (settings.TryGetValue("database", out var database))
        {
            properties["build_property.GoodbDatabase"] = database;
        }

        if (settings.TryGetValue("naming", out var naming))
        {
            properties["build_property.GoodbNamingConvention"] = naming;
        }

        if (settings.TryGetValue("accessibility", out var accessibility))
        {
            properties["build_property.GoodbAccessibility"] = accessibility;
        }

        return properties;
    }

    private static string JoinCSharp(IReadOnlyList<CodeFence> blocks) =>
        string.Join(
            "\n\n",
            blocks.Where(x => x.Language is "csharp" or "cs").Select(x => x.Content)
        );

    private static HashSet<string> DeclaredOrmIds() =>
        [
            .. typeof(DiagnosticDescriptors)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(x => x.GetValue(null))
                .OfType<Goodb.SourceGeneration.Diagnostics.DiagnosticDescriptor>()
                .Select(x => x.Id)
                .Where(x => x.StartsWith("ORM", StringComparison.Ordinal)),
        ];

    private static HashSet<string> ExampleIds() =>
        Directory.Exists(ExamplesFolder)
            ?
            [
                .. Directory
                    .GetFiles(ExamplesFolder, "*.md")
                    .Select(x => Path.GetFileNameWithoutExtension(x)),
            ]
            : [];

    private static HashSet<string> MissingIds()
    {
        if (!File.Exists(MissingListPath))
        {
            return [];
        }

        return
        [
            .. File.ReadAllLines(MissingListPath)
                .Select(line =>
                {
                    var hash = line.IndexOf('#');
                    return (hash >= 0 ? line[..hash] : line).Trim();
                })
                .Where(line => line.Length > 0),
        ];
    }

    private static ParsedExample ParseExampleFile(string raw)
    {
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var (settings, body) = ReadFrontmatter(normalized);

        var exampleMatch = ExampleHeading().Match(body);
        var fixMatch = FixHeading().Match(body);

        if (!exampleMatch.Success || !fixMatch.Success || fixMatch.Index < exampleMatch.Index)
        {
            throw new InvalidOperationException(
                "Example file must contain '## Example' followed by '## Fix'."
            );
        }

        var exampleSection = body[(exampleMatch.Index + exampleMatch.Length)..fixMatch.Index];
        var fixSection = body[(fixMatch.Index + fixMatch.Length)..];
        var (exampleSettings, fixSettings) = SplitSectionSettings(settings);
        settings.TryGetValue("verify", out var verifyMode);

        return new ParsedExample(
            verifyMode,
            exampleSettings,
            fixSettings,
            ExtractFences(exampleSection),
            ExtractFences(fixSection)
        );
    }

    private static (Dictionary<string, string> Settings, string Body) ReadFrontmatter(string text)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (settings, text);
        }

        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);

        if (end < 0)
        {
            return (settings, text);
        }

        foreach (var line in text[4..end].Split('\n'))
        {
            var trimmed = line.Trim();

            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            var colon = trimmed.IndexOf(':');

            if (colon > 0)
            {
                settings[trimmed[..colon].Trim()] = trimmed[(colon + 1)..].Trim();
            }
        }

        return (settings, text[(end + 5)..]);
    }

    private static List<CodeFence> ExtractFences(string markdown)
    {
        var fences = new List<CodeFence>();
        var lines = markdown.Split('\n');
        var i = 0;

        while (i < lines.Length)
        {
            var open = FenceOpen().Match(lines[i]);

            if (!open.Success)
            {
                i += 1;
                continue;
            }

            var marker = open.Groups[1].Value;
            var info = open.Groups[2].Value.Trim();
            var space = info.IndexOf(' ');
            var language = space >= 0 ? info[..space] : info;
            var filename = space >= 0 ? info[(space + 1)..].Trim() : null;
            var body = new List<string>();
            i += 1;

            while (i < lines.Length && !IsFenceClose(lines[i], marker))
            {
                body.Add(lines[i]);
                i += 1;
            }

            fences.Add(new CodeFence(language, filename, string.Join("\n", body) + "\n"));
            i += 1;
        }

        return fences;
    }

    private static bool IsFenceClose(string line, string marker)
    {
        var trimmed = line.TrimEnd();

        return trimmed.Length >= marker.Length && trimmed.All(c => c == marker[0]);
    }

    [GeneratedRegex("^## Example\\s*$", RegexOptions.Multiline)]
    private static partial Regex ExampleHeading();

    [GeneratedRegex("^## Fix\\s*$", RegexOptions.Multiline)]
    private static partial Regex FixHeading();

    [GeneratedRegex("^(`{3,}|~{3,})(.*)$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex("^(\\d+)_(.+)\\.goml$")]
    private static partial Regex MigrationFilePattern();

    private sealed record CodeFence(string Language, string? Filename, string Content);

    private sealed record SectionRun(bool HasSources, IReadOnlyList<Diagnostic> Diagnostics);

    private sealed record ParsedExample(
        string? VerifyMode,
        Dictionary<string, string> ExampleSettings,
        Dictionary<string, string> FixSettings,
        IReadOnlyList<CodeFence> ExampleBlocks,
        IReadOnlyList<CodeFence> FixBlocks
    );
}
