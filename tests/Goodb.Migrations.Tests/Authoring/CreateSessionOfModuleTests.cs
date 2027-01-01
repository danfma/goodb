using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a session value that another module reads (123).</summary>
public class CreateSessionOfModuleTests
{
    private const string Common = """
        module common
        session tenant_id: Uuid
        trait Tenanted { tenant_id: Uuid @default(session.tenant_id); rules { postgres::policy(tenant_id == session.tenant_id) } }
        """;

    private const string Orders =
        "module orders; entity Order extending common.Tenanted { id: Int @primary }";

    private const string Shared = "session tenant_id: Uuid @setting(\"app.tenant\")";

    private const string OwnOrders =
        "module orders; "
        + Shared
        + "; entity Order { tenant_id: Uuid @default(session.tenant_id); id: Int @primary; rules { postgres::policy(tenant_id == session.tenant_id) } }";

    private static readonly string SharedCommon = Common.Replace("session tenant_id: Uuid", Shared);

    [Test]
    public async Task The_module_without_tables_is_written_with_its_value_before_who_reads_it()
    {
        var text = Schemas.Created([], Common, Orders);

        await Assert.That(text).Contains("create module common");
        await Assert.That(text).Contains("create session tenant_id: Uuid");
        await Assert.That(text).Contains("@default(common.session.tenant_id)");
        await Assert.That(text).Contains("postgres::policy(tenant_id == common.session.tenant_id)");
        await Assert.That(Schemas.Created([text], Common, Orders)).IsEmpty();
        await Assert.That(Schemas.Difference([text], Common, Orders).IsEmpty).IsTrue();
    }

    [Test]
    public async Task One_value_in_place_of_one_for_each_module_changes_nothing_of_the_policy()
    {
        var first = Schemas.Created([], OwnOrders);
        var text = Schemas.Created([first], SharedCommon, Orders);

        await Assert
            .That(Running(text))
            .Contains("remove postgres::policy(tenant_id == session.tenant_id)")
            .And.Contains("add postgres::policy(tenant_id == common.session.tenant_id)");

        await Assert.That(text).Contains("this runs no SQL");

        // The value that nothing reads any more is for a person to drop, as any is.
        var dropped = "module orders\ndrop session tenant_id";

        await Assert.That(Schemas.Created([first, text, dropped], SharedCommon, Orders)).IsEmpty();

        await Assert
            .That(Schemas.Difference([first, text, dropped], SharedCommon, Orders).IsEmpty)
            .IsTrue();
    }

    // Both would hold at once, and no session of the application has the value of the first any more.
    [Test]
    public async Task Another_setting_is_another_policy_which_a_person_decides()
    {
        var first = Schemas.Created([], OwnOrders);
        var text = Schemas.Created([first], Common, Orders);

        await Assert
            .That(Running(text).Where(x => x.Contains("policy(", StringComparison.Ordinal)))
            .IsEmpty();

        await Assert
            .That(text)
            .Contains("// remove postgres::policy(tenant_id == session.tenant_id)")
            .And.Contains("// add postgres::policy(tenant_id == common.session.tenant_id)");
    }

    [Test]
    public async Task The_module_of_the_value_is_kept_once_nothing_that_stays_reads_it()
    {
        var first = Schemas.Created([], SharedCommon, Orders);
        var text = Schemas.Created([first], OwnOrders);

        await Assert
            .That(
                Running(text).Any(x => x.StartsWith("keep module common", StringComparison.Ordinal))
            )
            .IsTrue();

        await Assert.That(Schemas.Created([first, text], OwnOrders)).IsEmpty();
    }

    [Test]
    public async Task The_module_of_the_value_waits_while_a_policy_that_stays_reads_it()
    {
        var first = Schemas.Created([], Common, Orders);

        var text = Schemas.Created(
            [first],
            "module orders; entity Order { tenant_id: Uuid; id: Int @primary }"
        );

        await Assert
            .That(Running(text).Any(x => x.StartsWith("keep module", StringComparison.Ordinal)))
            .IsFalse();

        await Assert.That(text).Contains("// keep module common");
    }

    [Test]
    public async Task An_entity_that_comes_back_brings_the_module_of_its_value_back()
    {
        var first = Schemas.Created([], Common, Orders);
        var gone = Schemas.Created([first], "module shop; entity Item { id: Int @primary }");

        var text = Schemas.Created(
            [first, gone],
            "module shop; entity Item { id: Int @primary }",
            Common,
            Orders
        );

        await Assert.That(text).Contains("restore module common");
        await Assert.That(text).Contains("restore entity Order");
    }

    // The policy is of the own module, and the default of the member that it holds is not.
    [Test]
    public async Task The_module_of_the_value_waits_for_the_default_of_a_member_that_a_policy_holds()
    {
        var first = Schemas.Created(
            [],
            Common,
            "module orders; session tenant_id: Uuid; entity Order { id: Int @primary; "
                + "tenant_id: Uuid @default(common.session.tenant_id); "
                + "rules { postgres::policy(tenant_id == session.tenant_id) } }"
        );

        var text = Schemas.Created(
            [first],
            "module orders; session tenant_id: Uuid; entity Order { id: Int @primary }"
        );

        await Assert
            .That(Running(text).Any(x => x.StartsWith("keep ", StringComparison.Ordinal)))
            .IsFalse();

        await Assert.That(text).Contains("// keep module common");
    }

    // The policy of what comes back waits for a person, and so does the module that it reads.
    [Test]
    public async Task The_module_of_the_value_waits_for_a_policy_that_comes_back()
    {
        const string item = "module shop; entity Item { id: Int @primary }";
        const string plain = "module orders; entity Order { tenant_id: Uuid; id: Int @primary }";

        var first = Schemas.Created([], Common, Orders, item);
        const string gone = "keep entity orders.Order";

        var text = Schemas.Created([first, gone], item, plain);

        await Assert.That(text).Contains("restore entity Order");

        await Assert
            .That(Running(text).Any(x => x.StartsWith("keep module", StringComparison.Ordinal)))
            .IsFalse();
    }

    private static IReadOnlyList<string> Running(string text) =>
        [
            .. text.Split('\n')
                .Select(x => x.Trim())
                .Where(x => !x.StartsWith("//", StringComparison.Ordinal)),
        ];
}
