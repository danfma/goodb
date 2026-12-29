using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes for <c>@when_deleted(delete | null)</c> (084).</summary>
public sealed class CreateWhenDeletedTests
{
    private const string DefaultSchema = """
        module app;
        entity Account { id: Int @primary; }
        entity Lead { id: Int @primary; }
        entity Contract {
            id: Int @primary;
            account: Account;
            lead: Lead?;
        }
        """;

    private const string WithRulesSchema = """
        module app;
        entity Account { id: Int @primary; }
        entity Lead { id: Int @primary; }
        entity Contract {
            id: Int @primary;
            account: Account @when_deleted(delete);
            lead: Lead? @when_deleted(null);
        }
        """;

    [Test]
    public async Task First_migration_writes_when_deleted_annotations()
    {
        var text = Schemas.Created([], WithRulesSchema);

        await Assert.That(text).Contains("account: Account @when_deleted(delete);");
        await Assert.That(text).Contains("lead: Lead? @when_deleted(null);");
    }

    [Test]
    public async Task Changing_delete_rules_emits_active_alter_member_without_todo_or_drop()
    {
        var initial = Schemas.Created([], DefaultSchema);
        var addRules = Schemas.Created([initial], WithRulesSchema);

        await Assert
            .That(Running(addRules))
            .Contains("alter account: Account @when_deleted(delete);");

        await Assert.That(Running(addRules)).Contains("alter lead: Lead? @when_deleted(null);");
        await Assert.That(addRules).DoesNotContain("todo").And.DoesNotContain("drop ");

        var removeRules = Schemas.Created([initial, addRules], DefaultSchema);

        await Assert.That(Running(removeRules)).Contains("alter account: Account;");
        await Assert.That(Running(removeRules)).Contains("alter lead: Lead?;");
        await Assert.That(removeRules).DoesNotContain("@when_deleted");
    }

    [Test]
    public async Task Inherited_when_deleted_from_abstract_and_trait_is_written_on_entity()
    {
        const string schema = """
            module app;
            entity Account { id: Int @primary; }
            entity Lead { id: Int @primary; }
            abstract entity Owned { account: Account @when_deleted(delete); }
            trait WithLead { lead: Lead? @when_deleted(null); }
            entity Contract extending Owned, WithLead { id: Int @primary; }
            """;

        var text = Schemas.Created([], schema);

        await Assert.That(text).Contains("account: Account @when_deleted(delete);");
        await Assert.That(text).Contains("lead: Lead? @when_deleted(null);");
    }

    [Test]
    public async Task Shared_part_null_round_trips_for_PostgreSql_alone()
    {
        const string schema = """
            module app;
            entity Lead { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } }
            entity Contract {
                id: Int @primary;
                tenant_id: Int;
                lead: Lead? by (tenant_id shared, id) @when_deleted(null);
            }
            """;

        var first = MigrationProposal.Of(
            [],
            new MigrationRequest(Schemas.Sources(schema), "init")
            {
                Target = TargetDatabase.PostgreSql,
            }
        );

        await Assert.That(first.Diagnostics.Where(x => x.IsError)).IsEmpty();

        await Assert
            .That(first.File!.Text)
            .Contains("lead: Lead? by (tenant_id shared, id) @when_deleted(null);");

        var lockText =
            $"goodb-migrations 1 naming=snake_case\ninit {MigrationHash.Of(first.File.Text).Value} 1\n";

        var second = MigrationProposal.Of(
            [
                new MigrationDirectoryFile("migrations/0001_init.goml", first.File.Text),
                new MigrationDirectoryFile("migrations/migrations.lock", lockText),
            ],
            new MigrationRequest(Schemas.Sources(schema), "next")
            {
                Target = TargetDatabase.PostgreSql,
            }
        );

        await Assert.That(second.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(second.File).IsNull();
    }

    private static IEnumerable<string> Running(string text) =>
        text.Split('\n')
            .Select(x => x.Trim())
            .Where(x => !x.StartsWith("//", StringComparison.Ordinal));
}
