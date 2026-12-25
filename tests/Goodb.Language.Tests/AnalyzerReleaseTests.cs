using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// The descriptors are not Roslyn's, so its release tracking does not see them: every number is listed in the release
// files of the generator, with its category and severity, and no other is.
public sealed class AnalyzerReleaseTests
{
    private static readonly string[] ReleaseFiles =
    [
        "AnalyzerReleases.Shipped.md",
        "AnalyzerReleases.Unshipped.md",
    ];

    [Test]
    public async Task Every_diagnostic_is_listed_in_a_release_file()
    {
        var declared = typeof(DiagnosticDescriptors)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(x => x.GetValue(null))
            .OfType<DiagnosticDescriptor>()
            .Select(x => $"{x.Id} {x.Category} {x.DefaultSeverity}")
            .Distinct()
            .ToList();

        var listed = ReleaseFiles
            .SelectMany(x => File.ReadAllLines(Path.Combine(GeneratorFolder(), x)))
            .Where(x => x.StartsWith("ORM", StringComparison.Ordinal))
            .Select(x => x.Split('|', StringSplitOptions.TrimEntries))
            .Select(x => $"{x[0]} {x[1]} {x[2]}")
            .ToList();

        await Assert.That(declared.Except(listed)).IsEmpty();
        await Assert.That(listed.Except(declared)).IsEmpty();
        await Assert.That(listed.Count).IsEqualTo(declared.Count);
    }

    private static string GeneratorFolder([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "../../src/Goodb.SourceGeneration");
}
