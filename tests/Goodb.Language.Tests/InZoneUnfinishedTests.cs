using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests;

// Feature 093: a file that is still being written says only that it is not finished, and nothing of the time zone.
public sealed class InZoneUnfinishedTests
{
    private const string Unit =
        "module app; entity Sale { id: Int @primary; sold_at: DateTime } "
        + "query q(tz: String) { from s in Sale let local = s.sold_at ";

    private static readonly ProjectSettings Settings = new(
        "",
        "",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    [Arguments("in")]
    [Arguments("in zone tz")]
    [Arguments("in zone \"UTC\"")]
    [Arguments("in zone session::")]
    [Arguments("in zone s.")]
    public async Task A_file_cut_short_says_only_that(string typed)
    {
        var diagnostics = ProjectCheck
            .Run([new ProjectFile("schema/app.goql", Unit + typed)], Settings)
            .Diagnostics.Select(x => x.Descriptor.Id)
            .Distinct();

        await Assert.That(string.Join(' ', diagnostics)).IsEqualTo("ORM001");
    }
}
