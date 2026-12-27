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

    private const string General = "@postgres::policy(tenant_id == session::tenant_id)\n";

    private const string Student =
        "entity Student { id: Uuid @primary; tenant_id: Uuid; kind: Int; }";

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
    [Arguments("@postgres::policy(true, to: \"relay\")")]
    [Arguments("@postgres::policy(true, to: (\"relay\", \"dispatcher\"), name: \"all\")")]
    [Arguments(
        "@postgres::policy(kind == 1, to: \"relay\") @postgres::policy(true, to: \"audit\")"
    )]
    [Arguments("@postgres::policy(tenant_id == session::tenant_id, to: \"Audit Role\")")]
    public async Task A_policy_of_roles_is_accepted(string annotations)
    {
        await Assert.That(Ids(Tenant + General + annotations + Student)).IsEmpty();
    }

    [Test]
    public async Task A_trait_may_hold_the_policy_of_a_role_alone()
    {
        var ids = Ids(
            Tenant
                + "@postgres::policy(true, to: \"relay\")\ntrait Relayed { kind: Int; }\n"
                + General
                + "entity Student extending Relayed { id: Uuid @primary; tenant_id: Uuid; }"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("@postgres::policy(true, to: \"\")")]
    [Arguments("@postgres::policy(true, to: ())")]
    [Arguments("@postgres::policy(true, to: relay)")]
    [Arguments("@postgres::policy(true, to: \"public\")")]
    [Arguments("@postgres::policy(true, to: \"none\")")]
    [Arguments("@postgres::policy(true, to: (\"relay\", \"relay\"))")]
    [Arguments(
        "@postgres::policy(true, to: \"r234567890123456789012345678901234567890123456789012345678901234\")"
    )]
    [Arguments("@policy(true, to: \"relay\")")]
    // The lists of roles that reach the database are divided by control characters.
    [Arguments("@postgres::policy(true, to: \"relay\u0001audit\")")]
    [Arguments("@postgres::policy(true, to: \"relay\u0002audit\")")]
    // A line of C#, and a comment of a migration, would end there.
    [Arguments("@postgres::policy(true, to: \"relay\u2028audit\")")]
    public async Task An_invalid_role_reports_ORM520(string annotation)
    {
        await Assert.That(Ids(Tenant + General + annotation + Student)).Contains("ORM520");
    }

    [Test]
    public async Task A_policy_of_a_role_alone_reports_ORM521()
    {
        await Assert
            .That(Ids(Tenant + "@postgres::policy(true, to: \"relay\")\n" + Student))
            .IsEquivalentTo(["ORM521"]);
    }

    [Test]
    [Arguments(
        "@postgres::policy(true, to: \"relay\") @postgres::policy(kind == 1, to: \"relay\")"
    )]
    [Arguments(
        "@postgres::policy(session::tenant_id == tenant_id, name: \"x\") @postgres::policy(true, to: \"relay\", name: \"x\")"
    )]
    [Arguments(
        "@postgres::policy(true, to: \"a\", name: \"x\") @postgres::policy(true, to: \"b\", name: \"x\")"
    )]
    public async Task Two_policies_under_one_name_report_ORM522(string annotations)
    {
        await Assert.That(Ids(Tenant + General + annotations + Student)).IsEquivalentTo(["ORM522"]);
    }

    [Test]
    public async Task A_policy_for_every_role_still_has_to_read_a_value()
    {
        await Assert
            .That(Ids(Tenant + "@postgres::policy(true)\n" + Student))
            .IsEquivalentTo(["ORM358"]);
    }

    // The comparison of a policy of a role keeps nothing apart for the others.
    [Test]
    public async Task A_unique_is_warned_of_by_the_policy_of_every_role_alone()
    {
        var ids = Ids(
            Tenant
                + "@postgres::policy(kind <= 1 && session::tenant_id == session::tenant_id)\n"
                + "@postgres::policy(tenant_id == session::tenant_id, to: \"relay\")\n"
                + "@unique(tenant_id, kind)\n"
                + Student
        );

        await Assert.That(ids).Contains("ORM361");
    }
}
