using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Projects;

namespace Goodb.Language.Tests.Projects;

// What a language server shows is what these say: ORM530, as the build does.
public sealed class LineEndCheckTests
{
    private static readonly ProjectSettings Settings = new(
        "Project",
        "/project",
        NamingConvention.SnakeCase,
        default
    );

    [Test]
    public async Task The_check_of_a_project_warns_of_a_carriage_return_in_a_text()
    {
        var said = ProjectCheck.Run(
            [
                new ProjectFile(
                    "/project/schema/app.goql",
                    "module app;\r\nentity Item { id: Int @primary; note: String @default(\"a\r\nb\"); }\r\n"
                ),
            ],
            Settings
        );

        await Assert.That(said.Diagnostics.Select(x => x.Descriptor.Id)).IsEquivalentTo(["ORM530"]);
    }

    [Test]
    public async Task The_check_of_migrations_warns_of_it_too()
    {
        const string Text =
            "module app;\r\ncreate module app;\r\ncreate entity Item { id: Int @primary; note: String @default(\"a\r\nb\"); }\r\n";

        var said = MigrationCheck.Run(
            [
                new MigrationDirectoryFile("/project/migrations/0001_first.goml", Text),
                new MigrationDirectoryFile(
                    "/project/migrations/" + MigrationLock.FileName,
                    "goodb-migrations 1 naming=snake_case\nfirst "
                        + MigrationHash.Of(Text).Value
                        + " 1\n"
                ),
            ],
            Settings
        );

        await Assert.That(said.Select(x => x.Descriptor.Id)).IsEquivalentTo(["ORM530"]);
    }
}
