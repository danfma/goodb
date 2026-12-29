using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>What the names of a <c>@foreign_key</c> lead to (076).</summary>
public sealed class ForeignKeyNameTests
{
    private const string Rooms = """
        module catalog;

        entity Room {
            id: Uuid @primary;
            code: String @unique;
        }
        """;

    private const string Bookings = """
        module school;

        @foreign_key(room_code, on_delete: "cascade") -> catalog.Room(code)
        entity Booking {
            id: Uuid @primary;
            room_code: String;
        }
        """;

    [Test]
    [Arguments("room_code, on", "room_code: String")]
    [Arguments("Room(code)", "Room {")]
    [Arguments("code)", "code: String")]
    public async Task A_name_leads_to_its_declaration(string use, string declaration)
    {
        var files = new List<ProjectFile>
        {
            new("/sample/rooms.goql", Rooms),
            new("/sample/bookings.goql", Bookings),
        };

        var names = new NameIndex();
        ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        var name = names.At(
            "/sample/bookings.goql",
            Bookings.IndexOf(use, System.StringComparison.Ordinal)
        );

        var target = name!.Declaration!;
        var text = files.First(x => x.Path == target.FilePath).Text;

        await Assert.That(text[target.TextSpan.Start..]).StartsWith(declaration);
    }
}
