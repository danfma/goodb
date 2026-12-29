using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 065: what the build refuses of 'to:' (ORM520 to ORM522).
public sealed class RolePolicyDiagnosticsTests
{
    private const string Tenant = "module school;\nsession tenant_id: Uuid;\n";

    private const string General = "postgres::policy(tenant_id == session::tenant_id);";

    private static string Student(string rules) =>
        $"entity Student {{ id: Uuid @primary; tenant_id: Uuid; kind: Int; rules {{ {rules} }} }}";

    private static string[] Ids(string schema) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/school.goql", schema))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Results.SelectMany(x => x.Diagnostics)
                .Select(x => x.Id),
        ];

    [Test]
    [Arguments("postgres::policy(true, to: \"relay\");")]
    [Arguments("postgres::policy(true, to: (\"relay\", \"dispatcher\"), name: \"all\");")]
    [Arguments(
        "postgres::policy(kind == 1, to: \"relay\"); postgres::policy(true, to: \"audit\");"
    )]
    [Arguments("postgres::policy(tenant_id == session::tenant_id, to: \"Audit Role\");")]
    public async Task A_policy_of_roles_is_accepted(string rules)
    {
        await Assert.That(Ids(Tenant + Student($"{General} {rules}"))).IsEmpty();
    }

    [Test]
    public async Task A_trait_may_hold_the_policy_of_a_role_alone()
    {
        var ids = Ids(
            Tenant
                + "trait Relayed { kind: Int; rules { postgres::policy(true, to: \"relay\"); } }\n"
                + $"entity Student extending Relayed {{ id: Uuid @primary; tenant_id: Uuid; rules {{ {General} }} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("postgres::policy(true, to: \"\");")]
    [Arguments("postgres::policy(true, to: ());")]
    [Arguments("postgres::policy(true, to: relay);")]
    [Arguments("postgres::policy(true, to: \"public\");")]
    [Arguments("postgres::policy(true, to: \"none\");")]
    [Arguments("postgres::policy(true, to: (\"relay\", \"relay\"));")]
    [Arguments(
        "postgres::policy(true, to: \"r234567890123456789012345678901234567890123456789012345678901234\");"
    )]
    [Arguments("policy(true, to: \"relay\");")]
    // The lists of roles that reach the database are divided by control characters.
    [Arguments("postgres::policy(true, to: \"relay\u0001audit\");")]
    [Arguments("postgres::policy(true, to: \"relay\u0002audit\");")]
    // A line of C#, and a comment of a migration, would end there.
    [Arguments("postgres::policy(true, to: \"relay\u2028audit\");")]
    public async Task An_invalid_role_reports_ORM520(string rule)
    {
        await Assert.That(Ids(Tenant + Student($"{General} {rule}"))).Contains("ORM520");
    }

    [Test]
    public async Task A_policy_of_a_role_alone_reports_ORM521()
    {
        await Assert
            .That(Ids(Tenant + Student("postgres::policy(true, to: \"relay\");")))
            .IsEquivalentTo(["ORM521"]);
    }

    [Test]
    [Arguments(
        "postgres::policy(true, to: \"relay\"); postgres::policy(kind == 1, to: \"relay\");"
    )]
    [Arguments(
        "postgres::policy(session::tenant_id == tenant_id, name: \"x\"); postgres::policy(true, to: \"relay\", name: \"x\");"
    )]
    [Arguments(
        "postgres::policy(true, to: \"a\", name: \"x\"); postgres::policy(true, to: \"b\", name: \"x\");"
    )]
    public async Task Two_policies_under_one_name_report_ORM522(string rules)
    {
        await Assert.That(Ids(Tenant + Student($"{General} {rules}"))).IsEquivalentTo(["ORM522"]);
    }

    [Test]
    public async Task A_policy_for_every_role_still_has_to_read_a_value()
    {
        await Assert
            .That(Ids(Tenant + Student("postgres::policy(true);")))
            .IsEquivalentTo(["ORM358"]);
    }

    // The comparison of a policy of a role keeps nothing apart for the others.
    [Test]
    public async Task A_unique_is_warned_of_by_the_policy_of_every_role_alone()
    {
        var ids = Ids(
            Tenant
                + Student(
                    "postgres::policy(kind <= 1 && session::tenant_id == session::tenant_id); "
                        + "postgres::policy(tenant_id == session::tenant_id, to: \"relay\"); "
                        + "unique(tenant_id, kind);"
                )
        );

        await Assert.That(ids).Contains("ORM361");
    }

    [Test]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"select\");")]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"insert\");")]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"update\");")]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"delete\");")]
    [Arguments(
        "postgres::policy(true, to: \"relay\", for: \"select\"); postgres::policy(true, to: \"relay\", for: \"delete\");"
    )]
    [Arguments(
        "postgres::policy(true, to: \"relay\"); postgres::policy(true, to: \"relay\", for: \"delete\");"
    )]
    public async Task A_policy_of_a_role_for_one_command_is_accepted(string rules)
    {
        await Assert.That(Ids(Tenant + Student($"{General} {rules}"))).IsEmpty();
    }

    [Test]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"SELECT\");")]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"all\");")]
    [Arguments("postgres::policy(true, to: \"relay\", for: \"\");")]
    [Arguments("postgres::policy(true, to: \"relay\", for: select);")]
    [Arguments("postgres::policy(true, to: \"relay\", for: (\"select\", \"delete\"));")]
    [Arguments("postgres::policy(true, to: \"relay\", for: (\"select\"));")]
    public async Task What_is_not_one_of_the_four_commands_reports_ORM535(string rule)
    {
        await Assert.That(Ids(Tenant + Student($"{General} {rule}"))).IsEquivalentTo(["ORM535"]);
    }

    [Test]
    [Arguments("postgres::policy(tenant_id == session::tenant_id, for: \"select\");")]
    [Arguments("policy(tenant_id == session::tenant_id, for: \"delete\");")]
    public async Task A_command_without_a_role_reports_ORM535(string rule)
    {
        await Assert.That(Ids(Tenant + Student(rule))).IsEquivalentTo(["ORM535"]);
    }

    [Test]
    public async Task A_policy_of_one_command_alone_reports_ORM521()
    {
        await Assert
            .That(Ids(Tenant + Student("postgres::policy(true, to: \"relay\", for: \"select\");")))
            .IsEquivalentTo(["ORM521"]);
    }

    [Test]
    [Arguments(
        "postgres::policy(true, to: \"relay\", for: \"select\"); postgres::policy(kind == 1, to: \"relay\", for: \"select\");"
    )]
    [Arguments(
        "postgres::policy(true, to: \"relay\", for: \"select\", name: \"x\"); postgres::policy(true, to: \"relay\", for: \"delete\", name: \"x\");"
    )]
    // The name that 'for:' gives, written out on another policy.
    [Arguments(
        "postgres::policy(true, to: \"relay\", for: \"select\"); postgres::policy(true, to: \"audit\", name: \"student_relay_select_policy\");"
    )]
    public async Task Two_policies_of_one_name_and_a_command_report_ORM522(string rules)
    {
        await Assert.That(Ids(Tenant + Student($"{General} {rules}"))).IsEquivalentTo(["ORM522"]);
    }

    // What a trait has wrong is told once, where it is written, and not of each entity that has it.
    [Test]
    [Arguments("name: \"x\"", "name: \"x\"")]
    [Arguments("for: \"select\"", "for: \"select\"")]
    public async Task Two_policies_of_one_name_in_a_trait_report_ORM522_once(
        string first,
        string second
    )
    {
        var ids = Ids(
            $$"""
            {{Tenant}}
            trait Owned { tenant_id: Uuid; kind: Int; rules { {{General}} postgres::policy(true, to: "relay", {{first}}); postgres::policy(kind == 1, to: "relay", {{second}}); } }
            entity One extending Owned { id: Int @primary; }
            entity Two extending Owned { id: Int @primary; }
            entity Three extending Owned { id: Int @primary; }
            """
        );

        await Assert.That(ids).IsEquivalentTo(["ORM522"]);
    }
}
