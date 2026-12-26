using System.Threading.Tasks;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Migrations;

// Feature 039: an editor underlines where a line is missing, and it counts in characters, not in lines alone.
public sealed class MigrationLockEndTests
{
    private const string Header = "goodb-migrations 1 naming=snake_case";

    private static readonly string Entry = $"first sha256:{new string('a', 64)} 1";

    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task The_end_is_where_the_line_after_the_last_entry_starts(string newLine)
    {
        var text = Header + newLine + Entry + newLine + newLine;

        var end = EndOf(text);

        await Assert
            .That(end.TextSpan.Start)
            .IsEqualTo(Header.Length + Entry.Length + 2 * newLine.Length);
        await Assert.That(end.LineSpan.Start.Line).IsEqualTo(2);
    }

    [Test]
    public async Task The_end_of_a_lock_without_a_last_line_end_is_the_end_of_the_text()
    {
        var text = Header + "\n" + Entry;

        await Assert.That(EndOf(text).TextSpan.Start).IsEqualTo(text.Length);
    }

    [Test]
    public async Task The_end_of_a_lock_without_entries_is_after_its_header()
    {
        await Assert.That(EndOf(Header + "\n").TextSpan.Start).IsEqualTo(Header.Length + 1);
    }

    private static Goodb.SourceGeneration.Diagnostics.LocationInfo EndOf(string text) =>
        MigrationLock.Read("/project/migrations/migrations.lock", text).Lock!.End;
}
