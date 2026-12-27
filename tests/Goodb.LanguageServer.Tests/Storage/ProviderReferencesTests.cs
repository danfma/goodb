using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Goodb.LanguageServer.Storage;
using Goodb.SourceGeneration;

namespace Goodb.LanguageServer.Tests.Storage;

// Feature 059: the list of what brings no provider of PostgreSQL is written by hand, so it is held to the projects.
public sealed class ProviderReferencesTests
{
    [Test]
    public async Task Nothing_that_is_taken_to_bring_no_provider_of_PostgreSql_depends_on_it()
    {
        var brought = ProviderReferences.BringNoOtherProvider.SelectMany(DependenciesOf).ToList();

        await Assert.That(brought).DoesNotContain(ReferencedProviders.PostgreSql);
    }

    // The project and those that it references, however far.
    private static IEnumerable<string> DependenciesOf(string project) =>
        XDocument
            .Load(Path.Combine(Sources(), project, project + ".csproj"))
            .Descendants("ProjectReference")
            .Select(x => x.Attribute("Include")!.Value.Replace('\\', '/'))
            .Select(x => Path.GetFileNameWithoutExtension(x))
            .SelectMany(DependenciesOf)
            .Prepend(project);

    private static string Sources([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "../../../src"));
}
