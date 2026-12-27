namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of the policies of roles (065).</summary>
public class CreateRolePolicyTests
{
    private const string Session = "module app; session tenant_id: Uuid;";

    private const string General = "@postgres::policy(tenant_id == session::tenant_id)";

    private const string Dispatcher = "@postgres::policy(true, to: \"dispatcher\", name: \"all\")";

    private static string Schema(string annotations) =>
        $"{Session} {annotations} entity Note {{ id: Int @primary; level: Int; tenant_id: Uuid; }}";

    private static string First(string annotations) => Schemas.Created([], Schema(annotations));

    private static string[] Lines(string text) => [.. text.Split('\n').Select(x => x.Trim())];

    [Test]
    public async Task The_first_migration_writes_both_policies()
    {
        var text = First($"{General} {Dispatcher}");

        await Assert.That(text).Contains(General);
        await Assert.That(text).Contains(Dispatcher);
    }

    [Test]
    public async Task Nothing_is_written_when_nothing_changed()
    {
        var first = First($"{General} {Dispatcher}");

        var text = Schemas.Created([first], Schema($"{Dispatcher} {General}"));

        await Assert.That(text).DoesNotContain("policy");
    }

    // It widens, so a person decides.
    [Test]
    public async Task A_policy_of_a_role_that_is_added_is_left_to_be_decided()
    {
        var text = Schemas.Created([First(General)], Schema($"{General} {Dispatcher}"));

        await Assert.That(Lines(text)).Contains($"// add {Dispatcher};");
    }

    [Test]
    public async Task A_policy_of_a_role_that_is_gone_is_left_to_be_decided()
    {
        var text = Schemas.Created([First($"{General} {Dispatcher}")], Schema(General));

        await Assert.That(Lines(text)).Contains($"// remove {Dispatcher};");
    }

    [Test]
    public async Task Several_roles_are_written_and_a_renamed_member_is_asked_about()
    {
        const string narrow = "@postgres::policy(level > 1, to: (\"audit\", \"relay\"))";

        var text = Schemas.Created(
            [First($"{General} {narrow}")],
            $"{Session} {General} @postgres::policy(rank > 1, to: (\"relay\", \"audit\")) "
                + "entity Note { id: Int @primary; rank: Int; tenant_id: Uuid; }"
        );

        await Assert.That(Lines(text)).Contains("// rename level to rank;");

        await Assert
            .That(Lines(text))
            .Contains("// add @postgres::policy(rank > 1, to: (\"audit\", \"relay\"));");
    }

    // Feature 069: 'for:' is written, and tells one policy of a role from another.
    [Test]
    [Arguments("select")]
    [Arguments("insert")]
    [Arguments("update")]
    [Arguments("delete")]
    public async Task A_policy_of_one_command_is_written_with_its_command(string command)
    {
        var policy = $"@postgres::policy(true, to: \"janitor\", for: \"{command}\")";

        var first = First($"{General} {policy}");
        var added = Schemas.Created([First(General)], Schema($"{General} {policy}"));

        await Assert.That(first).Contains(policy);
        await Assert
            .That(Schemas.Created([first], Schema($"{General} {policy}")))
            .DoesNotContain("policy");
        await Assert.That(Lines(added)).Contains($"// add {policy};");
        await Assert.That(added).Contains($"lets its roles {command} rows");
    }

    [Test]
    public async Task A_policy_that_takes_another_command_is_removed_and_added()
    {
        const string read =
            "@postgres::policy(true, to: \"janitor\", for: \"select\", name: \"j\")";
        const string remove =
            "@postgres::policy(true, to: \"janitor\", for: \"delete\", name: \"j\")";

        var text = Schemas.Created([First($"{General} {read}")], Schema($"{General} {remove}"));

        await Assert.That(Lines(text)).Contains($"// remove {read};");
        await Assert.That(Lines(text)).Contains($"// add {remove};");
    }
}
