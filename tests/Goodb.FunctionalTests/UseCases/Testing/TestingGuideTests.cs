using System.Runtime.CompilerServices;

namespace Goodb.FunctionalTests.UseCases.Testing;

/// <summary>
/// A reader copies these from the guide: what it shows is what the tests here run. The other examples of the guide are
/// not compared: they are checked by hand, in a project of their own.
/// </summary>
public class TestingGuideTests
{
    [Test]
    [Arguments("cs", "Infra/TestDatabases.cs")]
    [Arguments("goql", "Domain/notebook.goql")]
    public async Task The_guide_shows_the_file_that_the_tests_run(string language, string file)
    {
        var guide = Read("../../docs/guides/testing.md");

        // The namespace is the reader's own.
        var shown = WithoutNamespace(Read(file));

        await Assert.That(BlocksOf(guide, language).Select(WithoutNamespace)).Contains(shown);
    }

    private static IEnumerable<string> BlocksOf(string guide, string language)
    {
        var fences = language == "cs" ? new[] { "cs", "csharp" } : [language];

        return fences.SelectMany(fence =>
            guide
                .Split($"```{fence}\n")
                .Skip(1)
                .Select(x => x[..x.IndexOf("```", StringComparison.Ordinal)])
        );
    }

    private static string WithoutNamespace(string code) =>
        string.Join(
            '\n',
            code.Split('\n').Where(x => !x.StartsWith("namespace ", StringComparison.Ordinal))
        );

    private static string Read(string file, [CallerFilePath] string thisFile = "")
    {
        var project = Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..");

        return File.ReadAllText(Path.Combine(project, file)).ReplaceLineEndings("\n");
    }
}
