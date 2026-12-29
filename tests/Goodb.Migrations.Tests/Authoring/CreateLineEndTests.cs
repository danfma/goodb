using Goodb.Migrations.Authoring;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// The line ends of a file are those of the checkout: Git may turn the <c>\r\n</c> of a text over several lines into
/// <c>\n</c>, or the other way. The lock takes both for the same file, and <c>create</c> takes them for the same schema.
/// </summary>
public class CreateLineEndTests
{
    private const string Schema = """
        module app;

        session tenant: String;

        entity Item {
          id: Int @primary;
          owner: String;
          note: String @default("first
        second") @check("length(note) > 0
        and 1 = 1", language: "sql", name: "item_note");
          kind: String @one_of("a
        b", "c");
          label: String @max_length(10);

          rules {
            postgres::policy(owner == session::tenant && owner != "no
        body");
          }
        }
        """;

    [Test]
    [Arguments("\n", "\n")]
    [Arguments("\r\n", "\r\n")]
    [Arguments("\n", "\r\n")]
    [Arguments("\r\n", "\n")]
    public async Task Line_ends_alone_are_no_change(string migrationEnds, string schemaEnds)
    {
        var first = Create([], WithEnds(Schema, migrationEnds));
        var file = first.File!;

        MigrationDirectoryFile[] checkout =
        [
            new(file.FileName.FileName, WithEnds(file.Text, migrationEnds)),
            new(MigrationLock.FileName, WithEnds(file.LockText, migrationEnds)),
        ];

        var again = Create(checkout, WithEnds(Schema, schemaEnds));

        await Assert.That(again.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(again.File?.Text).IsNull();
    }

    [Test]
    public async Task Semicolons_or_new_lines_alone_are_no_change()
    {
        var first = Create([], Schema);
        var file = first.File!;

        MigrationDirectoryFile[] checkout =
        [
            new(file.FileName.FileName, file.Text),
            new(MigrationLock.FileName, file.LockText),
        ];

        var withoutSemicolons = Schema.Replace(";", string.Empty);
        var again = Create(checkout, withoutSemicolons);

        await Assert.That(again.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(again.File?.Text).IsNull();
    }

    private static MigrationProposal Create(
        IReadOnlyList<MigrationDirectoryFile> files,
        string schema
    ) => MigrationProposal.Of(files, new MigrationRequest(Schemas.Sources(schema)));

    private static string WithEnds(string text, string lineEnd) =>
        text.Replace("\r\n", "\n").Replace("\n", lineEnd);
}
