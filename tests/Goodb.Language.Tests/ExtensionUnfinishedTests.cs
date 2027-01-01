using Goodb.SourceGeneration.Completions;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration;

/// <summary>An <c>extension</c> in which a line begins with no name: each such line is told once, and the next is read.</summary>
public sealed class ExtensionUnfinishedTests
{
    private const string Entity =
        "module shop\nentity Sale { id: Int @primary; total: Int }\nextension Sale {\n";

    [Test]
    [Arguments("  @stored\n  twice { this.total * 2 }\n}\n", "stored", 1)]
    [Arguments("  twice { this.total * 2 }\n  = 3\n}\n", "=", 1)]
    [Arguments("  1\n  2\n}\n", "1", 2)]
    [Arguments("  (\n", "(", 1)]
    public async Task A_line_that_begins_with_no_name_is_told_once(
        string members,
        string found,
        int count
    )
    {
        var project = ProjectCheck.Run(
            [new ProjectFile("/sample/a.goql", Entity + members)],
            RepositoryProjects.Settings
        );

        var told = project
            .Diagnostics.Select(x => x.Message)
            .Where(x => x.Contains("expected the name of a member but found"))
            .ToList();

        await Assert.That(told.Count).IsEqualTo(count);
        await Assert.That(told[0]).Contains(found);
    }

    [Test]
    [Arguments("  |\n}\n")]
    [Arguments("  |\n  twice { this.total * 2 }\n}\n")]
    [Arguments("  twice { this.total * 2 }\n  |\n")]
    [Arguments("  |@stored\n}\n")]
    public async Task A_cursor_where_a_member_begins_is_answered(string members)
    {
        var answer = Asked.At(Entity + members);

        await Assert.That(answer).IsNotNull();
    }
}
