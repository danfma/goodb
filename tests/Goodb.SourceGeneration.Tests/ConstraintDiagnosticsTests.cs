using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 012: constraint/annotation diagnostics (ORM029 unknown constraint, ORM030 type mismatch,
// ORM031 unknown member, ORM035 removed modifier, ORM036 invalid annotation).
public sealed class ConstraintDiagnosticsTests
{
    private static string[] DiagnosticIds(string schema)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/diag.goql", schema)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        return driver
            .GetRunResult()
            .Results.SelectMany(r => r.Diagnostics)
            .Select(d => d.Id)
            .ToArray();
    }

    [Test]
    public async Task Unknown_constraint_reports_ORM106()
    {
        var ids = DiagnosticIds("module d;\nentity E { id: Uuid @primary; a: String @bogus; }");
        await Assert.That(ids).Contains("ORM106");
    }

    [Test]
    public async Task Type_incompatible_constraint_reports_ORM030()
    {
        // max_length on an int member.
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid @primary; n: Int @max_length(5); }"
        );
        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Entity_constraint_unknown_member_reports_ORM031()
    {
        var ids = DiagnosticIds(
            """
            module d;

            entity E {
              id: Uuid @primary;
              a: String;

              rules {
                unique(a, ghost);
              }
            }
            """
        );

        await Assert.That(ids).Contains("ORM031").And.DoesNotContain("ORM105");
    }

    [Test]
    [Arguments("", "a: Int @primary;\nb: Int @primary;", "ORM036")]
    [Arguments("primary(b, c);", "a: Int @primary;\nb: Int;\nc: Int;", "ORM036")]
    [Arguments("primary(a, b);\nprimary(b, c);", "a: Int;\nb: Int;\nc: Int;", "ORM107")]
    [Arguments("primary(a, b);", "a: Int @primary;\nb: Int;", "ORM036")]
    public async Task A_second_primary_key_is_refused(string rules, string members, string id)
    {
        var rulesBlock = string.IsNullOrEmpty(rules)
            ? string.Empty
            : $"\n  rules {{\n    {rules}\n  }}";

        var ids = DiagnosticIds(
            $$"""
            module d;

            entity E {
              {{members}}{{rulesBlock}}
            }
            """
        );

        await Assert.That(ids).Contains(id).And.DoesNotContain("ORM105");
    }

    [Test]
    [Arguments("", "a: Int @primary;")]
    [Arguments("primary(a, b);", "a: Int;\nb: Int;")]
    public async Task One_primary_key_is_accepted(string rules, string members)
    {
        var rulesBlock = string.IsNullOrEmpty(rules)
            ? string.Empty
            : $"\n  rules {{\n    {rules}\n  }}";

        var ids = DiagnosticIds(
            $$"""
            module d;

            entity E {
              {{members}}{{rulesBlock}}
            }
            """
        );

        await Assert.That(ids).IsEmpty();
    }

    // PostgreSQL keeps 63 bytes of a name.
    [Test]
    [Arguments(63, "1", "2", true)]
    [Arguments(62, "1", "2", false)]
    [Arguments(62, "é1", "é2", true)]
    public async Task Names_that_are_one_name_once_cut_report_ORM032(
        int common,
        string first,
        string second,
        bool duplicate
    )
    {
        var name = new string('n', common);

        var ids = DiagnosticIds(
            $$"""module d; entity E { id: Int @primary; a: Int @min(0, name: "{{name}}{{first}}") @max(9, name: "{{name}}{{second}}"); }"""
        );

        await Assert.That(ids.Contains("ORM032")).IsEqualTo(duplicate);
    }

    [Test]
    [Arguments(
        "first_member_whose_column_is_cut_by_postgres_to_the_name_of_another_one_1: Int; first_member_whose_column_is_cut_by_postgres_to_the_name_of_another_one_2: Int;"
    )]
    [Arguments("owner: E?; holder: Int? @column(\"owner_id\");")]
    public async Task Members_that_are_one_column_report_ORM013(string members)
    {
        var ids = DiagnosticIds($$"""module d; entity E { id: Int @primary; {{members}} }""");

        await Assert.That(ids).Contains("ORM013");
    }

    // The reference is named Owner in C#, so owner_id collides on the database column name (ORM013).
    [Test]
    public async Task A_member_named_like_the_key_of_a_reference_is_refused()
    {
        var ids = DiagnosticIds(
            """module d; entity E { id: Int @primary; owner: E?; owner_id: Int?; }"""
        );

        await Assert.That(ids).IsEquivalentTo(["ORM013"]);
    }

    [Test]
    public async Task Entities_whose_tables_are_one_name_once_cut_report_ORM013()
    {
        var name = "An" + new string('a', 70);

        var ids = DiagnosticIds(
            $$"""module d; entity {{name}}b { id: Int @primary; } entity {{name}}c { id: Int @primary; }"""
        );

        await Assert.That(ids).Contains("ORM013");
    }

    [Test]
    [Arguments("Date", "min(\"tomorrow\")")]
    [Arguments("Date", "max(5)")]
    [Arguments("Time", "range(\"08:00\", \"25:00\")")]
    public async Task A_bound_that_is_no_date_or_time_is_refused(string type, string constraint)
    {
        var ids = DiagnosticIds(
            $$"""module d; entity E { id: Int @primary; at: {{type}} @{{constraint}}; }"""
        );

        await Assert.That(ids).Contains("ORM058");
    }

    // A concurrency member starts at 0 and each update adds 1 to it, which no member of these types takes.
    [Test]
    [Arguments("String")]
    [Arguments("Char")]
    [Arguments("Bool")]
    [Arguments("Uuid")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Date")]
    [Arguments("Time")]
    public async Task A_concurrency_member_that_cannot_count_reports_ORM030(string type)
    {
        var ids = DiagnosticIds(
            $$"""module d; entity E { id: Int @primary; version: {{type}} @concurrency; }"""
        );

        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Two_entities_of_one_written_table_name_report_one_ORM013()
    {
        var ids = DiagnosticIds(
            """module d; entity UserA { id: Int @primary; } entity User_a { id: Int @primary; }"""
        );

        await Assert.That(ids.Count(x => x == "ORM013")).IsEqualTo(1);
    }

    // An allowed value that the column cannot hold is refused, as 'n in […]' is in a check.
    [Test]
    [Arguments("n: Int @one_of(1, 2.5);")]
    [Arguments("n: Long @one_of(1e1);")]
    [Arguments("n: Byte @one_of(1, 300);")]
    [Arguments("n: Short? @one_of(40000);")]
    [Arguments("n: Int @one_of(3000000000);")]
    public async Task A_value_of_one_of_that_an_integer_cannot_hold_reports_ORM058(string member)
    {
        var ids = DiagnosticIds($"module d; entity E {{ id: Int @primary; {member} }}");

        await Assert.That(ids).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("n: Int @one_of(-1, 2);")]
    [Arguments("n: Byte @one_of(0, 255);")]
    [Arguments("n: Double @one_of(1, 2.5);")]
    [Arguments("n: Decimal @one_of(1, 2.5);")]
    [Arguments("n: Int @max(2.5);")]
    public async Task A_value_or_a_bound_that_the_member_compares_with_is_taken(string member)
    {
        var ids = DiagnosticIds($"module d; entity E {{ id: Int @primary; {member} }}");

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_value_of_one_of_of_more_than_one_character_is_refused_for_a_Char()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity E { id: Int @primary; c: Char @one_of(\"ab\"); }"
        );

        await Assert.That(diagnostics.Single()).StartsWith("ORM058 ");
        await Assert.That(diagnostics.Single()).Contains("write one character in quotes");
    }

    [Test]
    public async Task Removed_modifier_reports_ORM105()
    {
        var ids = DiagnosticIds("module d;\nentity E { id: Uuid primary; }");
        await Assert.That(ids).Contains("ORM105");
    }

    [Test]
    public async Task Scalar_with_unknown_base_reports_ORM033()
    {
        var ids = DiagnosticIds(
            "module d;\nscalar Bad extending Nope @min_length(1);\nentity E { id: Uuid @primary; }"
        );
        await Assert.That(ids).Contains("ORM033");
    }

    [Test]
    public async Task Inheritance_duplicate_member_reports_ORM034()
    {
        var ids = DiagnosticIds(
            "module d;\nabstract entity A { x: Int; }\nentity B extending A { id: Uuid @primary; x: Int; }"
        );
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Unknown_base_reports_ORM034()
    {
        var ids = DiagnosticIds("module d;\nentity B extending Ghost { id: Uuid @primary; }");
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Duplicate_as_name_reports_ORM032()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid @primary; a: String @unique(name: \"dup\"); b: String @unique(name: \"dup\"); }"
        );
        await Assert.That(ids).Contains("ORM032");
    }

    [Test]
    public async Task Unknown_annotation_reports_ORM106()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid @primary; a: String @foo(\"x\"); }"
        );
        await Assert.That(ids).Contains("ORM106");
    }

    [Test]
    [Arguments("n: Double @max(1e3);")]
    [Arguments("n: Double @range(-1.5E+3, 2.5e-3);")]
    [Arguments("n: Double @one_of(-1e1, 2E2);")]
    [Arguments("n: Float @check(n > -1e-3 && n < 1E3);")]
    // As in C#, a double, which a whole number is computed with.
    [Arguments("n: Int @check(n * 1e3 > 0);")]
    public async Task A_number_with_an_exponent_is_a_number_of_a_constraint(string member)
    {
        var ids = DiagnosticIds($"module d;\nentity E {{ id: Int @primary; {member} }}");

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("n: Double @max(1e);", "ORM001")]
    [Arguments("n: Double @max(1.e3);", "ORM001")]
    [Arguments("n: Double @max(1e+);", "ORM001")]
    [Arguments("n: Double @max(1e400);", "ORM058")]
    [Arguments("n: String @max_length(1e2);", "ORM118")]
    public async Task A_number_with_an_exponent_that_no_constraint_takes_is_refused(
        string member,
        string id
    )
    {
        var ids = DiagnosticIds($"module d;\nentity E {{ id: Int @primary; {member} }}");

        await Assert.That(ids).Contains(id);
    }

    // Units are another matter: they never took one.
    [Test]
    [Arguments("query big() { from e in E where e.n > 1e3 select e }")]
    [Arguments("query big() { from e in E where e.n > -1e3 select e }")]
    [Arguments("mutation raise(id: Int) { update E e where e.id == id set { e.n = 1e3 } }")]
    public async Task A_number_with_an_exponent_is_still_no_value_of_a_unit(string unit)
    {
        var ids = DiagnosticIds("module d;\nentity E { id: Int @primary; n: Double; }\n" + unit);

        await Assert.That(ids).Contains("ORM001");
    }
}
