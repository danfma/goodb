namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of session values and policies (041).</summary>
public class CreatePolicyTests
{
    private const string Session = "module app; session tenant_id: Uuid;";

    private const string Member = "tenant_id: Uuid @default(session::tenant_id);";

    private const string Tenant = "postgres::policy(tenant_id == session::tenant_id)";

    private static string Schema(string rules, string members = Member)
    {
        var block = string.IsNullOrWhiteSpace(rules) ? string.Empty : $" rules {{ {rules} }}";

        return $"{Session} entity Note {{ id: Int @primary; level: Int; {members}{block} }}";
    }

    private static string First(string rules) => Schemas.Created([], Schema(rules));

    [Test]
    public async Task The_first_migration_declares_the_value_and_the_policy()
    {
        var text = First($"{Tenant};");

        await Assert.That(text).Contains("create session tenant_id: Uuid;");
        await Assert.That(text).Contains("create entity Note {");
        await Assert.That(text).Contains($"{Tenant};");
        await Assert.That(text).Contains("@default(session::tenant_id)");
    }

    [Test]
    public async Task A_setting_of_its_own_is_written()
    {
        var text = Schemas.Created(
            [],
            "module app; session tenant_id: Uuid @setting(\"legacy.tenant\"); "
                + $"entity Note {{ id: Int @primary; {Member} rules {{ {Tenant}; }} }}"
        );

        await Assert
            .That(text)
            .Contains("create session tenant_id: Uuid @setting(\"legacy.tenant\");");
    }

    // The tenant of a database that several modules divide among them.
    [Test]
    public async Task Several_modules_may_read_one_setting()
    {
        const string setting = "session tenant_id: Uuid @setting(\"app.tenant\");";

        var text = Schemas.Created(
            [],
            $"module app; {setting} entity Note {{ id: Int @primary; {Member} rules {{ {Tenant}; }} }}",
            $"module shop; {setting} entity Item {{ id: Int @primary; {Member} rules {{ {Tenant}; }} }}"
        );

        await Assert
            .That(text.Split("create session tenant_id: Uuid @setting(\"app.tenant\");").Length)
            .IsEqualTo(3);
    }

    [Test]
    public async Task The_type_of_a_setting_that_modules_share_changes_in_one_migration()
    {
        static string Module(string name, string type) =>
            $"module {name}; session tenant: {type} @setting(\"platform.tenant\"); entity E {{ id: Int @primary; }}";

        static string[] Modules(string type) => [Module("app", type), Module("shop", type)];

        var text = Schemas.Created([Schemas.Created([], Modules("Uuid"))], Modules("String"));

        await Assert
            .That(text.Split("alter session tenant: String @setting(\"platform.tenant\");").Length)
            .IsEqualTo(3);
    }

    [Test]
    public async Task A_policy_that_is_added_runs()
    {
        var text = Schemas.Created(
            [First($"{Tenant};")],
            Schema($"{Tenant}; postgres::policy(level <= 3 && tenant_id == session::tenant_id);")
        );

        await Assert
            .That(Lines(text))
            .Contains("add postgres::policy(level <= 3 && tenant_id == session::tenant_id);");
    }

    [Test]
    public async Task A_policy_that_is_gone_is_left_to_be_decided()
    {
        var text = Schemas.Created([First($"{Tenant};")], Schema(string.Empty));

        await Assert
            .That(Lines(text))
            .Contains("// remove postgres::policy(tenant_id == session::tenant_id);");

        await Assert.That(Running(text).Any(x => x.Contains("remove"))).IsFalse();
    }

    [Test]
    public async Task A_policy_that_changes_is_added_and_the_old_one_is_left_to_be_decided()
    {
        var text = Schemas.Created(
            [First($"{Tenant};")],
            Schema("postgres::policy(tenant_id == session::tenant_id || level == 0);")
        );

        await Assert
            .That(Lines(text))
            .Contains("add postgres::policy(tenant_id == session::tenant_id || level == 0);");

        await Assert
            .That(Lines(text))
            .Contains("// remove postgres::policy(tenant_id == session::tenant_id);");
    }

    [Test]
    public async Task A_policy_that_holds_on_fewer_databases_keeps_the_stricter_one()
    {
        var text = Schemas.Created(
            [First("policy(tenant_id == session::tenant_id);")],
            Schema($"{Tenant};")
        );

        await Assert
            .That(Lines(text))
            .Contains("// remove policy(tenant_id == session::tenant_id);");
    }

    [Test]
    public async Task A_member_that_a_staying_policy_reads_stays_too()
    {
        var text = Schemas.Created(
            [First($"{Tenant};")],
            Schema(string.Empty, members: string.Empty)
        );

        await Assert.That(Running(text).Any(x => x.Contains("keep"))).IsFalse();
        await Assert.That(Lines(text)).Contains("// keep tenant_id;");
    }

    [Test]
    public async Task A_value_that_is_gone_or_changes_while_it_is_read_is_left_to_be_decided()
    {
        var changed = Schemas.Created(
            [First($"{Tenant};")],
            "module app; session tenant_id: Uuid @setting(\"legacy.tenant\"); "
                + $"entity Note {{ id: Int @primary; level: Int; {Member} rules {{ {Tenant}; }} }}"
        );

        var gone = Schemas.Created(
            [First($"{Tenant};")],
            "module app; entity Note { id: Int @primary; level: Int; tenant_id: Uuid; }"
        );

        await Assert
            .That(Lines(changed))
            .Contains("// alter session tenant_id: Uuid @setting(\"legacy.tenant\");");

        await Assert.That(Lines(gone)).Contains("// drop session tenant_id;");

        await Assert.That(Running(gone).Any(x => x.Contains("drop session"))).IsFalse();
    }

    private static string[] Lines(string text) => [.. text.Split('\n').Select(x => x.Trim())];

    // The lines that are no comment, which are those that change the database.
    private static IEnumerable<string> Running(string text) =>
        Lines(text).Where(x => !x.StartsWith("//", System.StringComparison.Ordinal));
}
