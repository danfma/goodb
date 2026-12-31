using System;
using System.Collections.Generic;
using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes for <c>@checked_at(commit)</c> (097).</summary>
public sealed class CreateCheckedAtTests
{
    private const string AtOnce = """
        module app
        entity Team { id: Int @primary }
        entity Player { id: Int @primary; team: Team }
        """;

    private const string AtCommit = """
        module app
        entity Team { id: Int @primary }
        entity Player { id: Int @primary; team: Team @checked_at(commit) }
        """;

    [Test]
    public async Task The_first_migration_has_it_beside_the_delete_rule()
    {
        var text = Schemas.Created(
            [],
            """
            module app
            entity Team { id: Int @primary }
            abstract entity Member { team: Team @checked_at(commit) @when_deleted(delete) }
            entity Player extending Member { id: Int @primary }
            """
        );

        await Assert.That(text).Contains("team: Team @when_deleted(delete) @checked_at(commit)");
    }

    [Test]
    public async Task Entities_that_need_each_other_are_created()
    {
        var text = Schemas.Created(
            [],
            """
            module app
            entity Team { id: Int @primary; captain: Player @checked_at(commit) }
            entity Player { id: Int @primary; team: Team }
            """
        );

        await Assert.That(text).Contains("captain: Player @checked_at(commit)");
    }

    [Test]
    public async Task A_change_of_it_alters_the_member_and_drops_nothing()
    {
        var initial = Schemas.Created([], AtOnce);
        var given = Schemas.Created([initial], AtCommit);

        await Assert.That(Running(given)).Contains("alter team: Team @checked_at(commit)");
        await Assert.That(given).DoesNotContain("todo").And.DoesNotContain("drop ");

        var removed = Schemas.Created([initial, given], AtOnce);

        await Assert.That(Running(removed)).Contains("alter team: Team");
        await Assert.That(removed).DoesNotContain("@checked_at").And.DoesNotContain("drop ");
    }

    private static IEnumerable<string> Running(string text) =>
        text.Split('\n')
            .Select(x => x.Trim())
            .Where(x => !x.StartsWith("//", StringComparison.Ordinal));
}
