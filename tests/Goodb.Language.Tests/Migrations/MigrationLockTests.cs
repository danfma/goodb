using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

public sealed class MigrationLockTests
{
    private const string Header = "goodb-migrations 1 naming=snake_case";

    private const string Hash =
        "sha256:e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private const string Shop = $"create_shop {Hash} 1";
    private const string Email = $"add_email {Hash} 1";

    [Test]
    [Arguments($"{Header}\n{Shop}\n{Email}\n")]
    [Arguments($"{Header}\r\n{Shop}\r\n{Email}\r\n")]
    [Arguments($"\uFEFF{Header}\n{Shop}\n{Email}\n")]
    [Arguments($"{Header}\n{Shop}\n{Email}")]
    [Arguments($"{Header}\n{Shop}\n{Email}\n\n\r\n")]
    public async Task Reads_the_header_and_a_line_per_migration(string text)
    {
        var read = Read(text);

        await Assert.That(read.Diagnostics).IsEmpty();
        await Assert.That(read.Lock!.Convention).IsEqualTo(NamingConvention.SnakeCase);

        await Assert
            .That(string.Join(";", read.Lock!.Entries.Select(x => $"{x.Name} {x.Hash} {x.Line}")))
            .IsEqualTo($"create_shop {Hash} 2;add_email {Hash} 3");
    }

    [Test]
    public async Task Reads_the_verbatim_convention()
    {
        var read = Read("goodb-migrations 1 naming=verbatim\n");

        await Assert.That(read.Diagnostics).IsEmpty();
        await Assert.That(read.Lock!.Convention).IsEqualTo(NamingConvention.Verbatim);
    }

    [Test]
    [Arguments("", 1, "the first line has to be 'goodb-migrations 1 naming=…'")]
    [Arguments("\n", 1, "the first line has to be 'goodb-migrations 1 naming=…'")]
    [Arguments($"{Shop}\n", 1, "the first line has to be 'goodb-migrations 1 naming=…'")]
    [Arguments($"\n{Header}\n", 1, "the first line has to be 'goodb-migrations 1 naming=…'")]
    [Arguments(
        "goodb-migrations 1 naming=camelCase\n",
        1,
        "the first line has to be 'goodb-migrations 1 naming=…'"
    )]
    [Arguments(
        "goodb-migrations 0 naming=snake_case\n",
        1,
        "the first line has to be 'goodb-migrations 1 naming=…'"
    )]
    [Arguments(
        "goodb-migrations 01 naming=snake_case\n",
        1,
        "the first line has to be 'goodb-migrations 1 naming=…'"
    )]
    [Arguments($"{Header}\n\n{Shop}\n", 2, "an empty line")]
    [Arguments($"{Header}\n{Shop}\n{Shop}\n", 3, "'create_shop' is listed twice")]
    [Arguments($"{Header}\n{Shop} \n", 2, "a line is 'name sha256:… 1'")]
    [Arguments($"{Header}\ncreate_shop  {Hash} 1\n", 2, "a line is 'name sha256:… 1'")]
    [Arguments($"{Header}\ncreate_shop sha256:3f9a 1\n", 2, "a line is 'name sha256:… 1'")]
    [Arguments($"{Header}\n0001_create_shop.goml {Hash} 1\n", 2, "a line is 'name sha256:… 1'")]
    [Arguments($"{Header}\ncreate_shop {Hash}\n", 2, "a line is 'name sha256:… 1'")]
    [Arguments($"{Header}\ncreate_shop {Hash} 0\n", 2, "a line is 'name sha256:… 1'")]
    [Arguments($"{Header}\ncreate_shop {Hash} 01\n", 2, "a line is 'name sha256:… 1'")]
    [Arguments(
        $"{Header}\n{Shop}\n<<<<<<< HEAD\n{Email}\n=======\n{Email}\n>>>>>>> main\n",
        3,
        "a Git conflict is left in it"
    )]
    [Arguments($"<<<<<<< HEAD\n{Header}\n", 1, "a Git conflict is left in it")]
    public async Task Refuses_what_it_cannot_read_at_its_line(string text, int line, string why)
    {
        var (read, diagnostics) = Read(text);

        await Assert.That(read).IsNull();
        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0].Descriptor.Id).IsEqualTo("ORM234");
        await Assert.That(diagnostics[0].Location!.LineSpan.Start.Line + 1).IsEqualTo(line);

        await Assert
            .That(diagnostics[0].Message)
            .StartsWith($"migrations.lock cannot be read: {why}");
    }

    [Test]
    [Arguments("goodb-migrations 2 naming=snake_case\nwhatever a later version writes\n", 1)]
    [Arguments("goodb-migrations 2\n", 1)]
    [Arguments($"{Header}\n{Shop}\nadd_email {Hash} 2\n", 3)]
    public async Task Refuses_a_newer_language(string text, int line)
    {
        var (read, diagnostics) = Read(text);

        await Assert.That(read).IsNull();
        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0].Descriptor.Id).IsEqualTo("ORM248");
        await Assert.That(diagnostics[0].Location!.LineSpan.Start.Line + 1).IsEqualTo(line);

        await Assert
            .That(diagnostics[0].Message)
            .IsEqualTo("These migrations need goodb-migrations 2; this is 1. Update Goodb.");
    }

    private static MigrationLockReading Read(string text) =>
        MigrationLock.Read("migrations/migrations.lock", text);
}
