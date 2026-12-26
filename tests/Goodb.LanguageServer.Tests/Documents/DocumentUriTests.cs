using Goodb.LanguageServer.Documents;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Documents;

// Feature 039: the path that a URI names, and the URI of a path.
public sealed class DocumentUriTests
{
    private static readonly char Separator = Path.DirectorySeparatorChar;

    [Test]
    [Arguments("file:///shop/my%20app.goql", "/shop/my app.goql")]
    [Arguments("file://localhost/shop/app.goql", "/shop/app.goql")]
    [Arguments("file://server/share/app.goql", "//server/share/app.goql")]
    [Arguments("file://wsl%24/distro/app.goql", "//wsl$/distro/app.goql")]
    [Arguments("file://c:/shop/app.goql", "c:/shop/app.goql")]
    public async Task A_uri_names_a_path(string uri, string path)
    {
        await Assert.That(DocumentUri.From(uri).Path).IsEqualTo(path.Replace('/', Separator));
    }

    [Test]
    [Arguments("/shop/my app.goql", "file:///shop/my%20app.goql")]
    [Arguments("//server/share/app.goql", "file://server/share/app.goql")]
    public async Task A_path_has_a_uri(string path, string uri)
    {
        var named = DocumentUri.OfFile(path.Replace('/', Separator));

        await Assert.That(named.Value).IsEqualTo(uri);
    }
}
