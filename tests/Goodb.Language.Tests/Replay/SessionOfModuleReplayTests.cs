namespace Goodb.Language.Tests.Replay;

/// <summary>A session value that an entity of another module reads, in the migration language (123).</summary>
public class SessionOfModuleReplayTests
{
    private const string Created = """
        create module common
        create session tenant_id: Uuid

        create module orders
        create entity Order {
          id: Uuid @primary
          tenant_id: Uuid @default(common.session.tenant_id)
          rules { postgres::policy(tenant_id == common.session.tenant_id) }
        }
        """;

    [Test]
    public async Task The_setting_is_that_of_the_module_that_is_written()
    {
        var sql = Replayed.Sql(Replayed.State(Created));

        await Assert.That(sql).Contains("current_setting('common.tenant_id'");
        await Assert.That(sql).DoesNotContain("current_setting('orders.tenant_id'");
    }

    [Test]
    public async Task A_renamed_module_is_followed_by_what_reads_its_values()
    {
        var sql = Replayed.Sql(Replayed.State(Created, "rename module common to platform"));

        await Assert.That(sql).Contains("current_setting('platform.tenant_id'");
        await Assert.That(sql).DoesNotContain("common");
    }

    [Test]
    public async Task An_entity_that_comes_to_the_module_of_the_value_names_it_no_more()
    {
        var entity = Replayed
            .State(Created, "rename entity orders.Order to common.Order")
            .Modules.Single(x => x.ModuleName == "common")
            .Entities.Single();

        await Assert.That(entity.Properties[1].Default!.Text).IsEqualTo("session.tenant_id");
    }

    // A module without the value cannot be meant; one that has it was meant before, and still is.
    [Test]
    [Arguments("", "common.session.tenant_id")]
    [Arguments("module orders\ncreate session tenant_id: Uuid\n", "session.tenant_id")]
    public async Task An_entity_that_leaves_the_module_of_the_value_reads_it_still(
        string before,
        string written
    )
    {
        var entity = Replayed
            .State(
                "create module common\ncreate session tenant_id: Uuid\ncreate module orders\nmodule common\n"
                    + "create entity Order { id: Uuid @primary; tenant_id: Uuid @default(session.tenant_id) }",
                before + "rename entity common.Order to orders.Order"
            )
            .Modules.Single(x => x.ModuleName == "orders")
            .Entities.Single();

        await Assert.That(entity.Properties[1].Default!.Text).IsEqualTo(written);
    }

    [Test]
    [Arguments(
        "module common\ndrop session tenant_id",
        "'orders.Order' still reads 'session.tenant_id'"
    )]
    [Arguments(
        "module common\nalter session tenant_id: String",
        "'orders.Order' reads 'session.tenant_id'"
    )]
    [Arguments("keep module common", "'orders.Order' still reads 'common.session.tenant_id'")]
    [Arguments("drop module common", "'orders.Order' still reads 'common.session.tenant_id'")]
    public async Task What_an_entity_of_another_module_reads_stays(string change, string said)
    {
        await Assert.That(Replayed.Said(Created, change)).Contains(said);
    }

    [Test]
    [Arguments("common.session.other")]
    [Arguments("session.tenant_id")]
    [Arguments("missing.session.tenant_id")]
    public async Task A_value_that_is_not_there_is_refused_at_the_statement(string value)
    {
        var said = Replayed.Said(
            "create module common\ncreate session tenant_id: Uuid\ncreate module orders\n"
                + $"create entity Order {{ id: Uuid @primary; owner: Uuid; rules {{ postgres::policy(owner == {value}) }} }}"
        );

        await Assert.That(said).Contains($"'{value}' is not a session value");
    }

    // The module of the file has a value of that name, or none has.
    [Test]
    [Arguments(
        "create session tenant_id: Uuid",
        "create entity Order { id: Uuid @primary; owner: Uuid; rules { postgres::policy(owner == comon.session.tenant_id) } }"
    )]
    [Arguments(
        "create session tenant_id: Uuid",
        "create entity Order { id: Uuid @primary; owner: Uuid @default(comon.session.tenant_id) }"
    )]
    [Arguments(
        "create session tenant_id: Uuid",
        "create entity Order { id: Uuid @primary; owner: Uuid }\nalter entity Order { add postgres::policy(owner == comon.session.tenant_id) }"
    )]
    [Arguments(
        "create session tenant_id: Uuid",
        "create entity Order { id: Uuid @primary }\nalter entity Order { add owner: Uuid? @default(comon.session.tenant_id) }"
    )]
    public async Task A_wrong_module_names_the_one_that_has_the_value(string session, string entity)
    {
        var said = Replayed.Said($"create module orders\n{session}\n{entity}");

        await Assert
            .That(said)
            .Contains("'comon.session.tenant_id' is not a session value of module 'comon'")
            .And.Contains("write 'session.tenant_id'");
    }

    [Test]
    public async Task A_name_that_no_module_has_says_the_module_that_reads_it()
    {
        var said = Replayed.Said(
            "create module orders\n"
                + "create entity Order { id: Uuid @primary; owner: Uuid; rules { postgres::policy(owner == session.tenant_id) } }"
        );

        await Assert.That(said).Contains("is not a session value of module 'orders'");
    }

    // As of a function (072): a kept module serves kept tables alone, in whatever order the two come.
    [Test]
    [Arguments(
        "create entity Order { id: Uuid @primary; owner: Uuid; rules { postgres::policy(owner == common.session.tenant_id) } }"
    )]
    [Arguments(
        "create entity Order { id: Uuid @primary; owner: Uuid @default(common.session.tenant_id) }"
    )]
    public async Task A_new_entity_reads_no_value_of_a_kept_module(string entity)
    {
        var said = Replayed.Said(
            "create module common\ncreate session tenant_id: Uuid\nkeep module common",
            $"create module orders\n{entity}"
        );

        await Assert.That(said).Contains("module 'common' is kept; restore it first");
    }

    [Test]
    public async Task An_entity_that_comes_back_reads_no_value_of_a_kept_module()
    {
        const string kept = "module orders\nkeep entity Order\nkeep module common";

        var refused = Replayed.Said(Created, kept, "module orders\nrestore entity Order");

        var taken = Replayed.State(
            Created,
            kept,
            "restore module common\nmodule orders\nrestore entity Order"
        );

        await Assert.That(refused).Contains("module 'common' is kept; restore it first");
        await Assert.That(Replayed.Sql(taken)).Contains("current_setting('common.tenant_id'");
    }

    // A schema takes it, so a file by hand may have it too; it is one name with that without the module.
    [Test]
    public async Task The_own_module_may_be_written_and_is_not_kept()
    {
        var entity = Replayed
            .State(
                """
                create module orders
                create session tenant_id: Uuid
                create entity Order {
                  id: Uuid @primary
                  tenant_id: Uuid @default(orders.session.tenant_id)
                  rules { postgres::policy(tenant_id == orders.session.tenant_id) }
                }
                """,
                """
                module orders
                alter entity Order {
                  add postgres::policy(id != orders.session.tenant_id)
                  add other: Uuid @default(orders.session.tenant_id)
                  remove postgres::policy(tenant_id == session.tenant_id)
                }
                alter entity Order { remove postgres::policy(id != orders.session.tenant_id); add postgres::policy(other == session.tenant_id) }
                """
            )
            .Modules.Single()
            .Entities.Single();

        await Assert
            .That(entity.Properties.Select(x => x.Default?.Text).OfType<string>())
            .IsEquivalentTo(["session.tenant_id", "session.tenant_id"]);
    }

    [Test]
    public async Task A_setting_that_changes_reaches_the_entities_of_the_other_module()
    {
        var sql = Replayed.Sql(
            Replayed.State(
                Created,
                "module common\nalter session tenant_id: Uuid @setting(\"app.tenant\")"
            )
        );

        await Assert.That(sql).Contains("current_setting('app.tenant'");
        await Assert.That(sql).DoesNotContain("common.tenant_id");
    }
}
