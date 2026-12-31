namespace Goodb.SourceGeneration.Names;

public sealed class RepositoryDrawTests
{
    [Test]
    public async Task No_project_is_left_out_once_as_many_are_drawn_as_there_are_projects()
    {
        var projects = (string[][])
            [
                [.. Enumerable.Range(0, 100).Select(x => $"large {x}")],
                ["small 0"],
                [.. Enumerable.Range(0, 20).Select(x => $"middle {x}")],
            ];

        var drawn = RepositoryDraw.Order(projects, new Random(39));

        await Assert
            .That(drawn.Take(projects.Length).Select(x => x.Split(' ')[0]).Order())
            .IsEquivalentTo(["large", "middle", "small"]);

        await Assert.That(drawn.Order()).IsEquivalentTo(projects.SelectMany(x => x).Order());
    }
}
