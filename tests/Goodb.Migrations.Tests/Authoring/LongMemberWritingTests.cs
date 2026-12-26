using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// A member is one line while it has at most 100 columns (038). Every text that 'Created' gives is replayed, so the
// wrapped form is also read back.
public class LongMemberWritingTests
{
    private const string Before =
        "create module m; create entity Item { id: Int @primary; code: Int?; }";

    private const string Project = "module m; entity Item { id: Int @primary; ";

    [Test]
    public async Task A_member_of_100_columns_stays_on_one_line()
    {
        var pattern = new string('a', 61);

        var text = Created([Before], Project + $"code: Int?; {Added(pattern)} }}");

        await Assert.That(text).Contains($"\n  add note: String? @regex(\"{pattern}\") @unique;\n");
    }

    [Test]
    public async Task A_longer_member_puts_each_annotation_after_the_first_on_its_own_line()
    {
        var pattern = new string('a', 62);

        var text = Created([Before], Project + $"code: Int?; {Added(pattern)} }}");

        await Assert
            .That(text)
            .Contains($"\n  add note: String? @regex(\"{pattern}\")\n    @unique;\n");
    }

    [Test]
    public async Task A_member_of_a_new_entity_is_wrapped_too()
    {
        var pattern = new string('a', 70);

        var text = Created([], Project + Added(pattern) + " }");

        await Assert
            .That(text)
            .Contains($"\n  note: String? @regex(\"{pattern}\")\n    @unique;\n");
    }

    [Test]
    public async Task A_member_inside_a_declare_block_counts_both_indents()
    {
        var pattern = new string('a', 59);

        var text = Created([Before], Project + $"code: String? @regex(\"{pattern}\") @unique; }}");

        await Assert.That(text).Contains("declare {");
        await Assert
            .That(text)
            .Contains($"\n    alter code: String? @regex(\"{pattern}\")\n      @unique;\n");
    }

    private static string Added(string pattern) => $"note: String? @regex(\"{pattern}\") @unique;";
}
