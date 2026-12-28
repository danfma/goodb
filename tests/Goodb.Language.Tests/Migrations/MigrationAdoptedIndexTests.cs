using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// Feature 063: 'adopt @index(…)' in 'alter entity'.
public sealed class MigrationAdoptedIndexTests
{
    [Test]
    [Arguments("@index(a, b desc)")]
    [Arguments("@unique(a, where: b > 0, name: \"k\")")]
    [Arguments("@postgres::index(a, using: \"gin\")")]
    public async Task Reads_each_kind_of_index(string index)
    {
        var file = Parse($"alter entity A {{ adopt {index}; add {index}; }}");

        await Assert.That(Messages(file)).IsEmpty();

        var changes = ((AlterEntity)file.Statements[0]).Changes.Cast<AddIndex>().ToList();

        await Assert.That(changes[0].IsAdopted).IsTrue();
        await Assert.That(changes[1].IsAdopted).IsFalse();
    }

    [Test]
    [Arguments("adopt @unique(a);")]
    [Arguments("adopt @primary(a);")]
    [Arguments("adopt @postgres::policy(true);")]
    [Arguments("adopt name: String;")]
    public async Task Refuses_what_is_no_index(string change)
    {
        var file = Parse($"alter entity A {{ {change} keep b; }}");

        await Assert.That(Messages(file)).Contains("an index after 'adopt'");
        await Assert.That(((AlterEntity)file.Statements[0]).Changes[^1]).IsTypeOf<KeepMember>();
    }
}
