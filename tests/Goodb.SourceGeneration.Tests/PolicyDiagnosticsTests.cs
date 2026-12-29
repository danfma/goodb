using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 041: what the build refuses of 'session' and '@policy' (ORM355 to ORM361).
public sealed class PolicyDiagnosticsTests
{
    private const string Tenant = "module school;\nsession tenant_id: Uuid;\n";

    private const string Owned =
        ""
        + "entity Student { id: Uuid @primary; tenant_id: Uuid @default(session::tenant_id); rules { postgres::policy(tenant_id == session::tenant_id); } }";

    private static Diagnostic[] Diagnostics(string schema)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/school.goql", schema)
        );

        return driver
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results.SelectMany(x => x.Diagnostics)
            .ToArray();
    }

    private static string[] Ids(string schema) => Diagnostics(schema).Select(x => x.Id).ToArray();

    [Test]
    public async Task A_policy_over_a_session_value_is_accepted()
    {
        await Assert.That(Ids(Tenant + Owned)).IsEmpty();
    }

    [Test]
    [Arguments("n + session::i > 0")]
    [Arguments("session::i - n > 0")]
    [Arguments("session::i * session::i / 2 % 3 > n")]
    [Arguments("-session::i < n")]
    [Arguments("(n & session::i) + 1 > 0")]
    [Arguments("r + session::d > 0")]
    [Arguments("session::i + 1.5 > n")]
    public async Task A_policy_that_computes_with_a_session_value_is_accepted(string condition)
    {
        var ids = Ids(
            "module school;\nsession i: Int;\nsession d: Double;\n"
                + $"entity Student {{ id: Uuid @primary; n: Int; r: Double; rules {{ postgres::policy({condition}); }} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_policy_of_a_trait_is_accepted()
    {
        var ids = Ids(
            Tenant
                + ""
                + "trait TenantOwned { tenant_id: Uuid; rules { postgres::policy(tenant_id == session::tenant_id); } }\n"
                + "entity Student extending TenantOwned { id: Uuid @primary; }"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("session a: Json;")]
    [Arguments("session a: JsonText;")]
    [Arguments("session a: Uuid?;")]
    [Arguments("session a: Missing;")]
    [Arguments("session a: Uuid @setting(\"tenant\");")]
    [Arguments("session a: Uuid @setting(\"app.'x\");")]
    [Arguments("session a: Uuid @setting(\"app. x\");")]
    [Arguments("session a: Uuid; session a: Int;")]
    [Arguments("session a: Uuid; session b: Int @setting(\"School.A\");")]
    [Arguments("session tenant_id_: Uuid; session tenant_id: Int;")]
    public async Task An_invalid_session_value_reports_ORM355(string declarations)
    {
        await Assert.That(Ids("module school;\n" + declarations)).Contains("ORM355");
    }

    [Test]
    [Arguments("session tenant: Uuid @setting(\"app.tenant_id\");", 0)]
    [Arguments("session tenant: Uuid @setting(\"App.Tenant_Id\");", 0)]
    [Arguments("session tenant: Int @setting(\"app.tenant_id\");", 1)]
    public async Task Several_modules_may_read_one_setting_of_one_type(
        string declaration,
        int refusals
    )
    {
        var ids = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/school.goql",
                    "module school;\nsession tenant_id: Uuid @setting(\"app.tenant_id\");"
                ),
                new TestAdditionalText("schema/shop.goql", "module shop;\n" + declaration)
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult()
            .Results.SelectMany(x => x.Diagnostics)
            .Select(x => x.Id);

        await Assert.That(ids).IsEquivalentTo(Enumerable.Repeat("ORM355", refusals));
    }

    [Test]
    [Arguments("session a: Set<Uuid>;")]
    [Arguments("session a;")]
    public async Task A_session_value_that_is_no_value_of_a_type_is_a_syntax_error(
        string declaration
    )
    {
        await Assert.That(Ids("module school;\n" + declaration)).Contains("ORM001");
    }

    [Test]
    [Arguments("postgres::policy(tenant_id == session::other);")]
    public async Task An_undeclared_session_value_of_a_policy_reports_ORM356(string policy)
    {
        var ids = Ids(
            Tenant + $"entity E {{ id: Uuid @primary; tenant_id: Uuid; rules {{ {policy} }} }}"
        );

        await Assert.That(ids).Contains("ORM356");
    }

    [Test]
    public async Task An_undeclared_session_value_of_a_default_reports_ORM356()
    {
        var ids = Ids(
            Tenant + "entity E { id: Uuid @primary; tenant_id: Uuid @default(session::other); }"
        );

        await Assert.That(ids).Contains("ORM356");
    }

    // The insert leaves the member to its default, which there is no value for: the error is that of the declaration.
    [Test]
    [Arguments("")]
    [Arguments("mutation add_note(id: Uuid) { insert Note n { n.id = id } }")]
    [Arguments(
        "mutation add_note(id: Uuid) { insert Note n { n.id = id } }\n"
            + "mutation put_note(id: Uuid) { insert Note n matched by n.id { n.id = id } else discard }"
    )]
    public async Task An_undeclared_session_value_of_a_default_is_told_once_at_the_default(
        string mutations
    )
    {
        var said = Diagnostics(
            "module school;\n"
                + "entity Note { id: Uuid @primary; tenant_id: Uuid @default(session::tenant_id); }\n"
                + mutations
        );

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(["ORM356"]);

        await Assert.That(said.Single().Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(1);
    }

    [Test]
    public async Task A_session_value_in_a_check_reports_ORM357()
    {
        var ids = Ids(
            Tenant
                + ""
                + "entity E { id: Uuid @primary; tenant_id: Uuid @check(tenant_id == session::tenant_id); }"
        );

        await Assert.That(ids).Contains("ORM357");
    }

    [Test]
    [Arguments("sqlite::policy(tenant_id == session::tenant_id);")]
    [Arguments("policy(tenant_id == tenant_id);")]
    [Arguments("policy(true);")]
    [Arguments("policy(n == session::tenant_id);")]
    [Arguments("policy(missing == session::tenant_id);")]
    [Arguments("policy(n + session::tenant_id > 0);")]
    public async Task An_invalid_policy_is_refused(string policy)
    {
        var ids = Ids(
            Tenant
                + $"entity E {{ id: Uuid @primary; tenant_id: Uuid; n: Int; rules {{ {policy} }} }}"
        );

        await Assert.That(ids).IsNotEmpty();
        await Assert.That(ids).DoesNotContain("ORM357");
    }

    [Test]
    [Arguments("policy;")]
    [Arguments("policy();")]
    public async Task A_policy_without_a_condition_is_refused(string policy)
    {
        var ids = Ids(
            Tenant + $"entity E {{ id: Uuid @primary; tenant_id: Uuid; rules {{ {policy} }} }}"
        );

        await Assert.That(ids).IsNotEmpty();
    }

    [Test]
    public async Task Two_names_for_one_policy_report_ORM359()
    {
        var ids = Ids(
            Tenant
                + ""
                + ""
                + "entity E { id: Uuid @primary; tenant_id: Uuid; rules { postgres::policy(tenant_id == session::tenant_id, name: \"one\"); postgres::policy(tenant_id != session::tenant_id, name: \"two\"); } }"
        );

        await Assert.That(ids).Contains("ORM359");
    }

    private const string Policy = "postgres::policy(tenant_id == session::tenant_id);";

    [Test]
    public async Task A_reference_that_does_not_share_the_compared_member_reports_ORM360()
    {
        var diagnostics = Diagnostics(
            Tenant
                + $"entity Course {{ id: Uuid @primary; tenant_id: Uuid; rules {{ {Policy} }} }}\n"
                + $"entity Student {{ id: Uuid @primary; tenant_id: Uuid; course: Course; rules {{ {Policy} }} }}"
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM360"]);

        var message = diagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("'tenant_id shared'").And.Contains("in 'by (...)'");
    }

    [Test]
    public async Task A_reference_that_shares_the_compared_member_is_not_warned_of()
    {
        var ids = Ids(
            Tenant
                + $"entity Course {{ id: Uuid @primary; tenant_id: Uuid; rules {{ {Policy} unique(tenant_id, id); }} }}\n"
                + "entity Student { id: Uuid @primary; tenant_id: Uuid; "
                + $"course: Course by (tenant_id shared, id); rules {{ {Policy} }} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments(
        "entity E { id: Uuid @primary; tenant_id: Uuid; email: String @unique; rules { postgres::policy(tenant_id == session::tenant_id); } }"
    )]
    [Arguments(
        "entity E { id: Uuid @primary; tenant_id: Uuid; email: String; n: Int; rules { postgres::policy(tenant_id == session::tenant_id); unique(email, where: n > 0); } }"
    )]
    public async Task A_unique_value_across_tenants_reports_ORM361(string entity)
    {
        await Assert.That(Ids(Tenant + entity)).IsEquivalentTo(["ORM361"]);
    }

    [Test]
    public async Task A_partial_unique_index_within_a_tenant_is_not_warned_of()
    {
        var ids = Ids(
            Tenant
                + $"entity E {{ id: Uuid @primary; tenant_id: Uuid; email: String @index; n: Int; rules {{ {Policy} unique(tenant_id, email, where: n > 0); }} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_unique_value_within_a_tenant_is_not_warned_of()
    {
        var ids = Ids(
            Tenant
                + $"entity E {{ id: Uuid @primary; tenant_id: Uuid; email: String; rules {{ {Policy} unique(tenant_id, email); }} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_policy_that_compares_under_or_compares_no_member()
    {
        var ids = Ids(
            Tenant
                + ""
                + "entity E { id: Uuid @primary; tenant_id: Uuid; n: Int; email: String @unique; rules { postgres::policy(tenant_id == session::tenant_id || n == 1); } }"
        );

        await Assert.That(ids).IsEquivalentTo(["ORM361"]);
    }

    // The tenant is a reference of each entity, and part of its key.
    private const string Shop =
        "entity Shop { id: Uuid @primary; rules { postgres::policy(id == session::tenant_id); } }\n";

    private const string ShopPolicy = "postgres::policy(shop == session::tenant_id);";

    private const string Shelf =
        $"entity Shelf {{ shop: Shop; id: Uuid; rules {{ {ShopPolicy} primary(shop, id); }} }}\n";

    [Test]
    public async Task A_reference_that_is_the_compared_member_is_not_warned_of()
    {
        var ids = Ids(Tenant + Shop + Shelf);

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_reference_that_shares_a_compared_reference_is_not_warned_of()
    {
        var ids = Ids(
            Tenant
                + Shop
                + Shelf
                + $"entity Box {{ shop: Shop; id: Uuid; shelf: Shelf by (shop shared, id); rules {{ {ShopPolicy} primary(shop, id); }} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_reference_that_does_not_share_a_compared_reference_reports_ORM360()
    {
        var ids = Ids(
            Tenant
                + Shop
                + Shelf
                + $"entity Box {{ shop: Shop; id: Uuid; shelf: Shelf; rules {{ {ShopPolicy} primary(shop, id); }} }}"
        );

        await Assert.That(ids).IsEquivalentTo(["ORM360"]);
    }

    [Test]
    [Arguments("unique(shelf, label);", false, new[] { "ORM345" })]
    [Arguments("unique(shop, label);", false, new string[0])]
    [Arguments("@unique", true, new[] { "ORM361" })]
    public async Task A_unique_value_is_told_apart_by_the_columns_of_its_references(
        string unique,
        bool onMember,
        string[] expected
    )
    {
        var labelLine = onMember ? $"  label: String {unique};" : "  label: String;";
        var ruleLine = onMember ? "" : $"\n    {unique}";

        var schema =
            Tenant
            + Shop
            + Shelf
            + "entity Box {\n"
            + "  shop: Shop;\n"
            + "  id: Uuid;\n"
            + labelLine
            + "\n"
            + "  shelf: Shelf by (shop shared, id);\n"
            + "  rules {\n"
            + $"    {ShopPolicy}\n"
            + "    primary(shop, id);"
            + ruleLine
            + "\n"
            + "  }\n"
            + "}";

        var said = Diagnostics(schema);

        await Assert.That(said.Select(x => x.Id)).IsEquivalentTo(expected);

        if (expected.Length == 1)
        {
            var diagnostic = said.Single();
            var span = diagnostic.Location.SourceSpan;
            var expectedLine = schema.Split('\n').TakeWhile(x => !x.Contains(unique)).Count();

            await Assert
                .That(diagnostic.Location.GetLineSpan().StartLinePosition.Line)
                .IsEqualTo(expectedLine);

            await Assert.That(schema.Substring(span.Start, span.Length)).IsEqualTo("unique");
        }
    }

    [Test]
    public async Task A_path_over_a_value_is_not_taken_for_a_reference()
    {
        var refused = Diagnostics(
            Tenant + "entity E { id: Uuid @primary; label: String @check(label.size == \"a\"); }"
        );

        await Assert
            .That(refused.Select(x => x.GetMessage(CultureInfo.InvariantCulture)).Single())
            .DoesNotContain("the key that the reference holds");
    }

    [Test]
    public async Task A_policy_that_goes_through_a_reference_says_what_to_write()
    {
        var refused = Diagnostics(
            Tenant
                + "entity Shop { id: Uuid @primary; }\n"
                + ""
                + "entity Shelf { id: Uuid @primary; shop: Shop; rules { postgres::policy(shop.id == session::tenant_id); } }"
        );

        await Assert
            .That(refused.Select(x => x.GetMessage(CultureInfo.InvariantCulture)).Single())
            .Contains("'shop' alone is the key that the reference holds");
    }
}
