using System.Linq;
using Goodb.SourceGeneration.Emit;

namespace Goodb.Language.Tests.Replay;

/// <summary>Session values and policies in the migration language (041).</summary>
public class PolicyReplayTests
{
    private const string Created = """
        create module app
        create session tenant_id: Uuid

        create
        entity Note {
          id: Uuid @primary
          tenant_id: Uuid @default(session::tenant_id)
          level: Int

          rules {
            postgres::policy(tenant_id == session::tenant_id)
          }
        }
        """;

    [Test]
    public async Task A_created_entity_holds_its_policy_and_its_session_default()
    {
        var sql = Replayed.Sql(Replayed.State(Created));
        var module = Replayed.State(Created).Modules.Single();

        await Assert.That(module.Sessions.Single().Setting).IsEqualTo("app.tenant_id");
        await Assert.That(module.Entities.Single().Policies.Count).IsEqualTo(1);

        await Assert
            .That(sql)
            .Contains("DEFAULT NULLIF(current_setting('app.tenant_id', true), '')::uuid");
    }

    [Test]
    public async Task A_policy_is_added_and_removed_by_its_condition_and_database()
    {
        var added = Replayed.State(
            Created,
            "module app\nalter entity Note { add postgres::policy(level <= 3 && tenant_id == session::tenant_id) }"
        );

        var removed = Replayed.State(
            Created,
            "module app\nalter entity Note { remove postgres::policy(tenant_id == session::tenant_id); add policy(tenant_id == session::tenant_id) }"
        );

        await Assert.That(added.Modules.Single().Entities.Single().Policies.Count).IsEqualTo(2);

        await Assert
            .That(removed.Modules.Single().Entities.Single().Policies.Single().HoldsEverywhere)
            .IsTrue();
    }

    // 215: ORM696 is of the sources. An applied migration is not written again, so the replay says
    // nothing of it. Whether SQLite takes the migration is said when it is applied.
    [Test]
    public async Task A_policy_of_every_database_is_replayed_for_SQLite_alone()
    {
        var brought = Created.Replace("postgres::policy", "policy");

        const string corrected =
            "module app\nalter entity Note { remove policy(tenant_id == session::tenant_id) }";

        var said = Replayed.Said(Replayed.Run(TargetDatabase.Sqlite, brought, corrected));

        await Assert.That(said).IsEqualTo("");
    }

    // The SQL of each statement runs where it stands (065).
    [Test]
    public async Task The_general_policy_is_not_taken_from_one_of_a_role_for_a_statement()
    {
        const string General = "postgres::policy(tenant_id == session::tenant_id)";
        const string OfRole = "postgres::policy(true, to: \"dispatcher\")";

        const string WithRole = "module app\nalter entity Note { add " + OfRole + "; }";

        var alone = Replayed.Said(
            Created,
            WithRole,
            $"module app\nalter entity Note {{ remove {General} }}\nalter entity Note {{ remove {OfRole} }}"
        );

        var together = Replayed.State(
            Created,
            WithRole,
            $"module app\nalter entity Note {{ remove {OfRole}; remove {General} }}"
        );

        var replaced = Replayed.State(
            Created,
            WithRole,
            $"module app\nalter entity Note {{ remove {General}; add postgres::policy(tenant_id == session::tenant_id && level <= 3) }}"
        );

        await Assert.That(alone).Contains("ORM521");
        await Assert.That(together.Modules.Single().Entities.Single().Policies.Count).IsEqualTo(0);
        await Assert.That(replaced.Modules.Single().Entities.Single().Policies.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("alter entity Note { remove policy(tenant_id == session::tenant_id) }")]
    [Arguments("alter entity Note { remove postgres::policy(level <= 3) }")]
    public async Task A_removal_of_a_policy_that_is_not_there_is_refused(string change)
    {
        var said = Replayed.Said(Created, "module app\n" + change);

        await Assert.That(said).Contains("ORM236");
    }

    [Test]
    [Arguments("drop session tenant_id", "ORM236")]
    [Arguments("alter entity Note { keep tenant_id }", "ORM")]
    [Arguments("alter entity Note { drop tenant_id }", "ORM")]
    [Arguments("create session other: Uuid @setting(\"app.tenant_id\")", "ORM355")]
    [Arguments("create session tenant_id: Uuid", "ORM236")]
    [Arguments("alter session missing: Uuid", "ORM236")]
    [Arguments("alter session tenant_id: String", "ORM")]
    [Arguments("alter @postgres::policy(level <= 3) entity Note { }", "ORM230")]
    public async Task What_would_leave_a_policy_without_its_parts_is_refused(
        string change,
        string expected
    )
    {
        var said = Replayed.Said(Created, "module app\n" + change);

        await Assert.That(said).Contains(expected);
    }

    [Test]
    public async Task A_renamed_member_is_renamed_in_the_policy_and_a_renamed_module_changes_the_setting()
    {
        var state = Replayed.State(
            Created,
            "module app\nalter entity Note { rename tenant_id to owner_id }",
            "rename module app to school"
        );

        var module = state.Modules.Single();

        await Assert.That(module.Sessions.Single().Setting).IsEqualTo("school.tenant_id");

        await Assert
            .That(
                Replayed.Said(
                    Created,
                    "module app\nalter entity Note { rename tenant_id to owner_id }"
                )
            )
            .IsEmpty();
    }

    [Test]
    public async Task A_session_that_nothing_reads_is_dropped()
    {
        var state = Replayed.State(
            "create module app\ncreate session clearance: Int",
            "module app\nalter session clearance: Long @setting(\"legacy.clearance\")",
            "module app\ndrop session clearance"
        );

        await Assert.That(state.Modules.Single().Sessions.Count).IsEqualTo(0);
    }
}
