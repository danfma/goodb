using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Tests.Files;

public class DirectoryReadingTests
{
    private const string Created =
        "create module shop;\ncreate entity Item {\n  id: Int @primary;\n}\n";

    [Test]
    public async Task A_file_with_a_byte_order_mark_is_read_to_be_applied()
    {
        var reading = Read("\uFEFF" + Created);

        await Assert.That(Told(reading)).IsEmpty();
        await Assert.That(reading.Directory).IsNotNull();
    }

    [Test]
    public async Task The_schema_of_the_history_is_refused_to_what_is_applied()
    {
        var reading = Read(Created.Replace("shop", "goodb"));

        await Assert.That(Told(reading)).Contains("ORM236");
        await Assert.That(reading.Directory).IsNull();
    }

    private static string Told(DirectoryReading reading) =>
        string.Join('\n', reading.Diagnostics.Select(x => $"{x.Descriptor.Id} {x.Message}"));

    private static DirectoryReading Read(string migration) =>
        TranslatedDirectory.From(
            [
                new MigrationDirectoryFile("migrations/0001_one.goml", migration),
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    $"goodb-migrations 1 naming=snake_case\none {MigrationHash.Of(migration).Value} 1\n"
                ),
            ],
            PostgreSqlMigrationDatabase.Instance.Changes
        );
}
