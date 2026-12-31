using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Completion tests for <c>update … order by … take … skip locked</c>.</summary>
public sealed class CompletionBoundedUpdateTests
{
    private const string Schema = """
        module app

        entity Job {
          id: Int @primary
          status: String
          run_at: Int
          worker: String?
        }

        """;

    [Test]
    public async Task Offers_order_by_and_take_after_where_on_update()
    {
        var labels = Asked.Labels(
            Schema + "mutation m(count: Int) { update Job j where j.status == \"ready\" | }"
        );

        await Assert.That(labels).Contains("where");
        await Assert.That(labels).Contains("order by");
        await Assert.That(labels).Contains("take");
        await Assert.That(labels).Contains("set");
    }

    [Test]
    public async Task Offers_take_after_order_by_on_update()
    {
        var labels = Asked.Labels(
            Schema
                + "mutation m(count: Int) { update Job j where j.status == \"ready\" order by j.run_at | }"
        );

        await Assert.That(labels).Contains("take");
        await Assert.That(labels).Contains("ascending");
        await Assert.That(labels).Contains("descending");
    }

    [Test]
    public async Task Offers_integer_parameters_after_take_on_update()
    {
        var labels = Asked.Labels(
            Schema
                + "mutation m(count: Int, worker: String) { update Job j where j.status == \"ready\" take | }"
        );

        await Assert.That(labels).Contains("count");
        await Assert.That(labels).DoesNotContain("worker");
    }

    [Test]
    public async Task Offers_skip_locked_and_set_after_take_and_suppresses_skip_locked_on_Sqlite_alone()
    {
        const string Body =
            Schema
            + "mutation m(count: Int) { update Job j where j.status == \"ready\" take count | }";

        var allDatabases = Asked.Labels(Body);
        var sqliteSettings = RepositoryProjects.Settings with { Database = TargetDatabase.Sqlite };
        var sqliteOnly = Asked.At(Body, sqliteSettings).Items.Select(x => x.Label).ToList();

        await Assert.That(allDatabases).Contains("skip locked");
        await Assert.That(allDatabases).Contains("set");
        await Assert.That(allDatabases).DoesNotContain("when");

        await Assert.That(sqliteOnly).Contains("set");
        await Assert.That(sqliteOnly).DoesNotContain("skip locked");
    }

    [Test]
    public async Task Offers_locked_after_take_skip_and_set_after_skip_locked()
    {
        var afterSkip = Asked.Labels(
            Schema
                + "mutation m(count: Int) { update Job j where j.status == \"ready\" take count skip | }"
        );

        var afterSkipLocked = Asked.Labels(
            Schema
                + "mutation m(count: Int) { update Job j where j.status == \"ready\" take count skip locked | }"
        );

        await Assert.That(afterSkip).Contains("locked");
        await Assert.That(afterSkipLocked).Contains("set");
    }

    [Test]
    public async Task Offers_optional_member_in_returning_of_bounded_update()
    {
        var labels = Asked.Labels(
            Schema
                + "mutation m(count: Int) { update Job j where j.status == \"ready\" take count set { j.status = \"running\" } returning j.| }"
        );

        await Assert.That(labels).Contains("worker");
        await Assert.That(labels).DoesNotContain("skip locked");
        await Assert.That(labels).DoesNotContain("locked");
    }

    [Test]
    public async Task Does_not_leak_skip_locked_or_locked_into_set_or_later_units()
    {
        var inSet = Asked.Labels(
            Schema
                + "mutation m(count: Int) { update Job j where j.status == \"ready\" take count skip locked set { | } }"
        );

        var inReturning = Asked.Labels(
            Schema
                + "mutation m(count: Int) { update Job j where j.status == \"ready\" take count skip locked set { j.status = \"running\" } returning | }"
        );

        await Assert.That(inSet).DoesNotContain("skip locked");
        await Assert.That(inSet).DoesNotContain("locked");
        await Assert.That(inReturning).DoesNotContain("skip locked");
        await Assert.That(inReturning).DoesNotContain("locked");
    }
}
