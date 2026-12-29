using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// Feature 036: one answer to who fills what an insert leaves out, which the rules, the statement and the documentation
// of the generated method read.
public sealed class InsertOmissionsTests
{
    private const string Text = """
        module shop;

        entity Album {
          id: Int @primary;
        }

        entity Playlist {
          id: Int @primary;
          tracks: List<Track>(index: rank);
        }

        entity Track {
          id: Int @primary @generated;
          playlist: Playlist;
          album: Album;
          rank: Int;
          plays: Int @default(0);
          version: Int @concurrency;
          title: String;
          note: String?;
        }

        mutation add(list: Int) { insert Track t { t.playlist = list } }

        mutation rename(id: Int) { update Track t where t.id == id set { t.title = "a" } }
        """;

    [Test]
    public async Task Each_member_left_out_is_of_the_one_that_fills_it()
    {
        var omitted = Of("add");

        await Assert.That(omitted.ByDatabase.Select(x => x.Name)).IsEquivalentTo(["id"]);

        await Assert
            .That(omitted.BySchema.Select(x => x.Name))
            .IsEquivalentTo(["plays", "version"]);

        await Assert.That(omitted.ByPosition.Select(x => x.Member.Name)).IsEquivalentTo(["rank"]);
        await Assert.That(omitted.ByNobody).IsEquivalentTo(["title", "album"]);
    }

    [Test]
    public async Task An_update_leaves_nothing_out()
    {
        await Assert.That(Of("rename")).IsEqualTo(InsertOmissions.None);
    }

    private static InsertOmissions Of(string mutation)
    {
        var checkedProject = ProjectCheck.Run(
            [new ProjectFile("schema/shop.goql", Text)],
            new ProjectSettings("", "", NamingConvention.SnakeCase, default)
        );

        var file = checkedProject.Files[0];
        var catalog = new EntityCatalog(checkedProject.Entities, string.Empty);
        var entity = catalog.Find("Track", "shop")!;

        return InsertOmissions.Of(
            file.Units.Commands.Single(x => x.Name == mutation),
            entity,
            catalog,
            NamingConvention.SnakeCase
        );
    }
}
