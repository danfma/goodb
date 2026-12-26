using Goodb.LanguageServer.Workspaces;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Workspaces;

// Feature 039: what the client tells of, by the folders that it says are open.
public sealed class WatchedAreaTests
{
    [Test]
    [Arguments("/work/shop", "/work/shop", true)]
    [Arguments("/work/shop/", "/work/shop", true)]
    [Arguments("/work/shop/", "/work/shop/schema", true)]
    [Arguments("/work/shop", "/work/shopping", false)]
    [Arguments("/work/shop/", "/work", false)]
    [Arguments("/", "/work", true)]
    public async Task A_folder_reaches_itself_and_what_is_below_it(
        string folder,
        string path,
        bool isReached
    ) => await Assert.That(new WatchedArea([folder]).Reaches(path)).IsEqualTo(isReached);
}
