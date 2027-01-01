using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>A member that an extension computes (106) is no part of a table, so no migration says anything of it.</summary>
public sealed class CreateComputedMemberTests
{
    private const string Shop = """
        module shop
        trait Named { first: String; last: String }
        entity Client extending Named { id: Int @primary }
        entity Sale { id: Int @primary; total: Decimal; day: Date; client: Client }
        view Dear { from s in Sale where s.total > 100 select { s.id; s.total } }

        """;

    private const string Extensions = """
        extension Date { quarter { (this.month + 2) / 3 } }
        extension Sale { doubled { this.total * 2 } quarter { this.day.quarter } }
        extension Named { full_name { this.first + this.last } }
        extension Dear { half { this.total / 2 } }
        """;

    [Test]
    public async Task An_extension_changes_no_migration()
    {
        var without = Created([], Shop);

        await Assert.That(without).Contains("create entity Sale");
        await Assert.That(Created([], Shop + Extensions)).IsEqualTo(without);
    }

    [Test]
    public async Task An_extension_that_comes_later_or_leaves_writes_none()
    {
        var first = Created([], Shop);

        await Assert.That(Created([first], Shop + Extensions)).IsEqualTo(string.Empty);

        await Assert
            .That(Created([first], Shop + Extensions.Replace("* 2", "* 3")))
            .IsEqualTo(string.Empty);

        await Assert
            .That(Created([first], Shop, "module other\n" + Extensions))
            .IsEqualTo(string.Empty);
    }
}
