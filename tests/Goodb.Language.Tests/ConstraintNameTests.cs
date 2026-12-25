using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// What PostgreSQL keeps of a name is 63 bytes, without half a character.
public sealed class ConstraintNameTests
{
    [Test]
    [Arguments("a", 70, 63)]
    [Arguments("é", 40, 31)]
    [Arguments("名", 30, 21)]
    [Arguments("😀", 20, 15)]
    [Arguments("a", 0, 0)]
    public async Task Keeps_whole_characters_up_to_63_bytes(string letter, int count, int kept)
    {
        var name = Repeated(letter, count);

        await Assert.That(ConstraintNames.AsStored(name)).IsEqualTo(Repeated(letter, kept));

        await Assert
            .That(ConstraintNames.Fits(name))
            .IsEqualTo(Encoding.UTF8.GetByteCount(name) <= 63);
    }

    [Test]
    [Arguments("t", 70, 58)]
    [Arguments("é", 40, 29)]
    [Arguments("😀", 20, 14)]
    public async Task Cuts_the_table_in_the_name_of_the_key_of_a_column(
        string letter,
        int count,
        int kept
    )
    {
        await Assert
            .That(ConstraintNames.OfColumnKey(Repeated(letter, count)))
            .IsEqualTo(Repeated(letter, kept) + "_pkey");
    }

    private static string Repeated(string letter, int count) =>
        string.Concat(Enumerable.Repeat(letter, count));
}
