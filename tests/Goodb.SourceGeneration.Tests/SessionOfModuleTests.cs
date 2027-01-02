using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 123: a value of the session that another module declares.</summary>
public sealed class SessionOfModuleTests
{
    private const string Common = """
        module common

        session tenant_id: Uuid

        trait Tenanted {
          tenant_id: Uuid @default(session.tenant_id)
          rules { postgres::policy(tenant_id == session.tenant_id) }
        }
        """;

    private const string Orders = """
        module orders

        entity Order extending common.Tenanted { id: Uuid @primary }

        query mine() {
          from o in Order
          where o.tenant_id == common.session.tenant_id
          select o
        }

        mutation add(id: Uuid) { insert Order o { o.id = id } }
        """;

    [Test]
    public async Task The_module_that_declares_the_value_gives_the_setting_and_the_only_record()
    {
        var generated = Generated(Common, Orders);

        await Assert.That(Problems(Common, Orders)).IsEmpty();
        await Assert.That(generated).Contains("record CommonSessionValues");
        await Assert.That(generated).DoesNotContain("OrdersSessionValues");
        await Assert.That(generated).Contains("current_setting('common.tenant_id'");
        await Assert.That(generated).DoesNotContain("current_setting('orders.tenant_id'");
        await Assert.That(generated).Contains(".CommonSessionValues>();");
        await Assert.That(generated).DoesNotContain("OtherValues = ");
    }

    // The value is read where it may be: a policy, a default and a unit of the module itself may name it too.
    [Test]
    public async Task The_value_is_written_in_a_policy_and_a_default_of_another_module()
    {
        const string orders = """
            module orders

            entity Order {
              id: Uuid @primary
              tenant_id: Uuid @default(common.session.tenant_id)
              rules { postgres::policy(tenant_id == common.session.tenant_id) }
            }

            query all() { from o in Order select o }
            """;

        await Assert.That(Problems(Common, orders)).IsEmpty();

        await Assert
            .That(Generated(Common, orders))
            .Contains("DEFAULT NULLIF(current_setting('common.tenant_id', true), '')::uuid");
    }

    [Test]
    public async Task A_table_that_reads_two_modules_needs_the_records_of_both()
    {
        const string orders = """
            module orders

            session tenant_id: Uuid

            entity Order extending common.Tenanted {
              id: Uuid @primary
              account: Uuid
              rules { postgres::policy(account == session.tenant_id) }
            }
            """;

        var generated = Generated(Common, orders);

        await Assert.That(Problems(Common, orders)).IsEmpty();
        await Assert.That(generated).Contains(".OrdersSessionValues), ");
        await Assert.That(generated).Contains("OtherValues = [typeof(");
        await Assert.That(generated).Contains(".CommonSessionValues)]");
        await Assert.That(generated).Contains("current_setting('common.tenant_id'");
        await Assert.That(generated).Contains("current_setting('orders.tenant_id'");
    }

    // A row, a parameter and a 'let' of a unit come before a module, as they did.
    [Test]
    [Arguments(
        "query q() { from common in Box where common.session.id == 1 select common { id } }"
    )]
    [Arguments("query q() { from b in Box let common = b.id where common == 1 select b { id } }")]
    [Arguments("mutation m() { delete Box common where common.session.id == 1 }")]
    [Arguments(
        "mutation m(n: Int) { update Box common where common.session.id == n set { common.seen = common.session.id } returning { common.session.id } }"
    )]
    [Arguments(
        "mutation m(n: Int, s: Meeting) { insert Box common matched by common.id { common.id = n; common.session = s } else update { common.seen = common.session.id } }"
    )]
    [Arguments(
        "mutation m() { delete Meeting m where any(from common in Box where common.session.id == m.id) }"
    )]
    [Arguments(
        "mutation m() { delete Box common where any(from m in Meeting where m.id == common.session.id) }"
    )]
    public async Task A_name_of_the_unit_comes_before_the_module(string unit)
    {
        var files = new[]
        {
            Common,
            "module orders\nentity Meeting { id: Int @primary }\nentity Box { id: Int @primary; seen: Int?; session: Meeting }\n"
                + unit,
        };

        await Assert.That(Problems(files)).IsEmpty();
        await Assert.That(Generated(files)).DoesNotContain("CommonSessionValues>();");
    }

    // The row is a name of its command alone.
    [Test]
    [Arguments(
        "mutation m(n: Int) { insert Box common { common.id = n; common.owner = session.own }; delete Box b where b.owner == common.session.tenant_id }"
    )]
    [Arguments(
        "mutation m(boxes: List<NewBox>) { insert Box b from common in boxes { b.id = common.id; b.owner = session.own }; delete Box b where b.owner == common.session.tenant_id }"
    )]
    public async Task The_module_is_read_again_after_the_command_whose_row_has_its_name(string unit)
    {
        var files = new[]
        {
            Common,
            "module orders\nsession own: Uuid\nentity Box { id: Int @primary; owner: Uuid }\nrecord NewBox { id: Int }\n"
                + unit,
        };

        // So the alias has the name of a module that the unit writes, which is refused.
        await Assert.That(Problems(files).Select(x => x.Id)).IsEquivalentTo(["ORM434"]);
    }

    [Test]
    [Arguments(
        "rules { postgres::policy(owner == common.session.other) }",
        "'common.session.other'"
    )]
    [Arguments(
        "rules { postgres::policy(owner == shared.session.tenant_id) }",
        "'common.session.tenant_id'"
    )]
    [Arguments(
        "rules { postgres::policy(owner == session.tenant_id) }",
        "'common.session.tenant_id'"
    )]
    public async Task A_policy_with_a_name_that_is_not_there_says_who_has_it(
        string rules,
        string said
    )
    {
        var problems = Problems(
            Common,
            $"module orders\nentity Order {{ id: Uuid @primary; owner: Uuid; {rules} }}"
        );

        await AssertUnknownAsync(problems, said, "schema/app1.goql");
    }

    [Test]
    [Arguments("common.session.other", "'common.session.other'")]
    [Arguments("shared.session.tenant_id", "'common.session.tenant_id'")]
    [Arguments("session.tenant_id", "'common.session.tenant_id'")]
    public async Task A_unit_and_a_default_with_a_name_that_is_not_there_say_who_has_it(
        string value,
        string said
    )
    {
        var unit = Problems(
            Common,
            "module orders\nentity Order { id: Uuid @primary }\n"
                + $"query q() {{ from o in Order where o.id == {value} select o }}"
        );

        var given = Problems(
            Common,
            $"module orders\nentity Order {{ id: Uuid @primary; owner: Uuid @default({value}) }}"
        );

        await AssertUnknownAsync(unit, said, "schema/app1.goql");
        await AssertUnknownAsync(given, said, "schema/app1.goql");
    }

    // 131: a value of a scalar with two bases has no type, and keeps no other error of a policy from being told.
    [Test]
    public async Task A_name_that_is_not_there_is_told_beside_a_value_without_one_type()
    {
        var problems = Problems(
            "module orders\nscalar Code extending String",
            "module orders\nscalar Code extending Int\nsession code: Code\n"
                + "entity Order { id: Uuid @primary; rules { postgres::policy(id == comon.session.tenant_id) } }",
            Common
        );

        await Assert.That(problems.Select(x => x.Id)).Contains("ORM356");
        await Assert.That(problems.Select(x => x.Id)).DoesNotContain("CS8785");
    }

    // The trait is wrong, and not each entity that extends it from another file.
    [Test]
    public async Task A_trait_that_reads_what_its_module_lacks_is_told_once_in_its_file()
    {
        var problems = Problems(
            "module common\ntrait Tenanted { tenant_id: Uuid; rules { postgres::policy(tenant_id == session.tenant_id) } }",
            "module orders\nsession tenant_id: Uuid\nentity Order extending common.Tenanted { id: Uuid @primary }",
            "module shop\nentity Item extending common.Tenanted { id: Uuid @primary }"
        );

        await AssertUnknownAsync(problems, "'orders.session.tenant_id'", "schema/app0.goql");
    }

    [Test]
    public async Task A_check_and_a_view_read_no_value_of_another_module()
    {
        var check = Problems(
            Common,
            "module orders\nentity Order { id: Uuid @primary; owner: Uuid; label: String; rules { check(owner == common.session.tenant_id && label != \"\") } }"
        );

        var view = Problems(
            Common,
            "module orders\nentity Order { id: Uuid @primary }\n"
                + "view Mine { from o in Order where o.id == common.session.tenant_id select { o.id } }"
        );

        await Assert.That(check.Select(x => x.Id)).IsEquivalentTo(["ORM357"]);

        await Assert
            .That(view.Single().GetMessage(CultureInfo.InvariantCulture))
            .Contains("common.session.tenant_id");
    }

    // ORM360: the tenant of both is one value, also where one of them writes its module; a value of its own is another.
    [Test]
    [Arguments("common.session.tenant_id", "share 'tenant_id shared'")]
    [Arguments("session.tenant_id", "compare no session value in common")]
    public async Task A_reference_is_judged_by_the_value_that_both_policies_compare(
        string value,
        string said
    )
    {
        var problems = Problems(
            Common,
            "module people\nentity Customer extending common.Tenanted { id: Int @primary; rules { unique(tenant_id, id) } }",
            "module orders\nsession tenant_id: Uuid\n"
                + "entity Order { id: Int @primary; customer: people.Customer; tenant_id: Uuid; "
                + $"rules {{ postgres::policy(tenant_id == {value}) }} }}"
        );

        await Assert
            .That(problems.Single().GetMessage(CultureInfo.InvariantCulture))
            .Contains(said);
    }

    // The database reads the name of a setting without regard to case, and so do the session and the rule of two declarations.
    [Test]
    public async Task A_setting_is_one_however_its_case_is_written()
    {
        var problems = Problems(
            Common.Replace(
                "session tenant_id: Uuid",
                "session tenant_id: Uuid @setting(\"app.tenant\")",
                StringComparison.Ordinal
            ),
            "module people\nentity Customer extending common.Tenanted { id: Int @primary; rules { unique(tenant_id, id) } }",
            "module orders\nsession tenant_id: Uuid @setting(\"App.Tenant\")\n"
                + "entity Order { id: Int @primary; customer: people.Customer; tenant_id: Uuid; "
                + "rules { postgres::policy(tenant_id == session.tenant_id) } }"
        );

        await Assert
            .That(problems.Single().GetMessage(CultureInfo.InvariantCulture))
            .Contains("share 'tenant_id shared'");
    }

    [Test]
    public async Task Returning_a_session_value_of_another_module_in_a_list_without_a_name_is_refused_at_its_place()
    {
        var mutation =
            "mutation m(id: Uuid) { delete Order o where o.id == id returning { common.session.tenant_id } }";

        var query =
            "query m(id: Uuid) { from o in Order where o.id == id select { common.session.tenant_id } }";

        var problems = Problems(Common, Orders + "\n" + mutation);
        var queryProblems = Problems(Common, Orders + "\n" + query);

        await Assert.That(problems).Count().IsEqualTo(1);
        await Assert.That(problems[0].Id).IsEqualTo("ORM001");

        await Assert
            .That(problems[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("a computed member is named, as in 'total = …'")
            .And.DoesNotContain("unexpected '}'");

        await Assert
            .That(problems[0].Location.GetLineSpan().StartLinePosition.Character)
            .IsEqualTo(mutation.IndexOf("common", StringComparison.Ordinal));

        await Assert
            .That(queryProblems[0].GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo(problems[0].GetMessage(CultureInfo.InvariantCulture));
    }

    [Test]
    [Arguments(
        "mutation m(id: Uuid) { delete Order o where o.id == id returning common.session.tenant_id }",
        "IReadOnlyList<global::System.Guid>"
    )]
    [Arguments(
        "mutation m(id: Uuid) { delete Order o where o.id == id returning one common.session.tenant_id }",
        "ValueTask<global::System.Guid?>"
    )]
    [Arguments(
        "mutation m(id: Uuid) { delete Order o where o.id == id returning { o.id; tenant = common.session.tenant_id } }",
        "MResult"
    )]
    public async Task Returning_reads_a_session_value_of_another_module(
        string unit,
        string expected
    )
    {
        var problems = Problems(Common, Orders + "\n" + unit);
        var generated = Generated(Common, Orders + "\n" + unit);

        await Assert.That(problems).IsEmpty();
        await Assert.That(generated).Contains(expected).And.Contains("CommonSessionValues>();");
    }

    private static async Task AssertUnknownAsync(
        ImmutableArray<Diagnostic> problems,
        string said,
        string file
    )
    {
        await Assert.That(problems.Select(x => x.Id)).IsEquivalentTo(["ORM356"]);
        await Assert.That(problems[0].GetMessage(CultureInfo.InvariantCulture)).Contains(said);
        await Assert.That(problems[0].Location.GetLineSpan().Path).EndsWith(file);
    }

    private static ImmutableArray<Diagnostic> Problems(params string[] files) =>
        Run(files).Diagnostics;

    private static string Generated(params string[] files) =>
        string.Join("\n", Run(files).GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(string[] files) =>
        GeneratorTestHarness
            .CreateDriver([
                .. files.Select((x, i) => new TestAdditionalText($"schema/app{i}.goql", x)),
            ])
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
