using Goodb.Migrations.Authoring.Writing;

namespace Goodb.Migrations.Tests.Authoring;

public sealed class ChangeLineTests
{
    private static readonly string Long = "@check(value != \"" + new string('x', 80) + "\")";

    [Test]
    public async Task The_comment_beside_a_change_stays_where_its_annotations_take_lines_of_their_own()
    {
        var change = ChangeLine.Writing("add", new MemberText("a: Int", ["@unique", Long]))
            with
        {
            Aside = "drop a;",
        };

        await Assert
            .That(change.Lines(2))
            .IsEquivalentTo([
                "add a: Int @unique   // drop a;",
                $"  {Long};",
            ]);
    }
}
