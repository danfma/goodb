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
    public async Task Unknown_constraint_reports_ORM029()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid { constraint primary; } a: String { constraint bogus; } }"
        );
        await Assert.That(ids).Contains("ORM029");
    }

    [Test]
    public async Task Type_incompatible_constraint_reports_ORM030()
    {
        // max_length on an int member.
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid { constraint primary; } n: Int { constraint max_length(5); } }"
        );
        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Entity_constraint_unknown_member_reports_ORM031()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid { constraint primary; } a: String; constraint unique on (a, ghost); }"
        );
        await Assert.That(ids).Contains("ORM031");
    }

    [Test]
    [Arguments("a: Int { constraint primary; } b: Int { constraint primary; }")]
    [Arguments("a: Int { constraint primary; } b: Int; constraint primary on (b);")]
    [Arguments("a: Int; b: Int; constraint primary on (a); constraint primary on (b);")]
    [Arguments("a: Int { constraint primary; } constraint primary on (a);")]
    public async Task A_second_primary_key_reports_ORM036(string members)
    {
        var ids = DiagnosticIds($$"""module d; entity E { {{members}} }""");

        await Assert.That(ids).Contains("ORM036");
    }

    [Test]
    [Arguments("a: Int { constraint primary; }")]
    [Arguments("a: Int; b: Int; constraint primary on (a, b);")]
    public async Task One_primary_key_is_accepted(string members)
    {
        var ids = DiagnosticIds($$"""module d; entity E { {{members}} }""");

        await Assert.That(ids).DoesNotContain("ORM036");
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
            $$"""module d; entity E { id: Int { constraint primary; } a: Int { constraint min(0) as {{name}}{{first}}; constraint max(9) as {{name}}{{second}}; } }"""
        );

        await Assert.That(ids.Contains("ORM032")).IsEqualTo(duplicate);
    }

    [Test]
    [Arguments(
        "first_member_whose_column_is_cut_by_postgres_to_the_name_of_another_one_1: Int; first_member_whose_column_is_cut_by_postgres_to_the_name_of_another_one_2: Int;"
    )]
    [Arguments("owner: E?; holder: Int? { annotation column(\"owner_id\"); }")]
    public async Task Members_that_are_one_column_report_ORM013(string members)
    {
        var ids = DiagnosticIds(
            $$"""module d; entity E { id: Int { constraint primary; } {{members}} }"""
        );

        await Assert.That(ids).Contains("ORM013");
    }

    // The key of the reference is a C# member of that name too, which is what is reported.
    [Test]
    public async Task A_member_named_like_the_key_of_a_reference_is_refused()
    {
        var ids = DiagnosticIds(
            """module d; entity E { id: Int { constraint primary; } owner: E?; owner_id: Int?; }"""
        );

        await Assert.That(ids).IsEquivalentTo(["ORM028"]);
    }

    [Test]
    public async Task Entities_whose_tables_are_one_name_once_cut_report_ORM013()
    {
        var name = "An" + new string('a', 70);

        var ids = DiagnosticIds(
            $$"""module d; entity {{name}}b { id: Int { constraint primary; } } entity {{name}}c { id: Int { constraint primary; } }"""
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
            $$"""module d; entity E { id: Int { constraint primary; } at: {{type}} { constraint {{constraint}}; } }"""
        );

        await Assert.That(ids).Contains("ORM058");
    }

    // A concurrency member starts at 0, which no column of these types takes.
    [Test]
    [Arguments("Bool")]
    [Arguments("Uuid")]
    [Arguments("DateTime")]
    [Arguments("LocalDateTime")]
    [Arguments("Date")]
    [Arguments("Time")]
    public async Task A_concurrency_member_that_cannot_start_at_zero_reports_ORM030(string type)
    {
        var ids = DiagnosticIds(
            $$"""module d; entity E { id: Int { constraint primary; } version: {{type}} { constraint concurrency; } }"""
        );

        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Two_entities_of_one_written_table_name_report_one_ORM013()
    {
        var ids = DiagnosticIds(
            """module d; entity UserA { id: Int { constraint primary; } } entity User_a { id: Int { constraint primary; } }"""
        );

        await Assert.That(ids.Count(x => x == "ORM013")).IsEqualTo(1);
    }

    [Test]
    public async Task Removed_modifier_reports_ORM035()
    {
        var ids = DiagnosticIds("module d;\nentity E { id: Uuid primary; }");
        await Assert.That(ids).Contains("ORM035");
    }

    [Test]
    public async Task Scalar_with_unknown_base_reports_ORM033()
    {
        var ids = DiagnosticIds(
            "module d;\nscalar Bad extending Nope { constraint min_length(1); }\nentity E { id: Uuid { constraint primary; } }"
        );
        await Assert.That(ids).Contains("ORM033");
    }

    [Test]
    public async Task Inheritance_duplicate_member_reports_ORM034()
    {
        var ids = DiagnosticIds(
            "module d;\nabstract entity A { x: Int; }\nentity B extending A { id: Uuid { constraint primary; } x: Int; }"
        );
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Unknown_base_reports_ORM034()
    {
        var ids = DiagnosticIds(
            "module d;\nentity B extending Ghost { id: Uuid { constraint primary; } }"
        );
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Duplicate_as_name_reports_ORM032()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid { constraint primary; } a: String { constraint unique as dup; } b: String { constraint unique as dup; } }"
        );
        await Assert.That(ids).Contains("ORM032");
    }

    [Test]
    public async Task Unknown_annotation_reports_ORM036()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Uuid { constraint primary; } a: String { annotation foo(\"x\"); } }"
        );
        await Assert.That(ids).Contains("ORM036");
    }

    [Test]
    [Arguments("n: Double { constraint max(1e3); }")]
    [Arguments("n: Double { constraint range(min = -1.5E+3, max = 2.5e-3); }")]
    [Arguments("n: Int { constraint one_of(-1e1, 2E2); }")]
    [Arguments("n: Float; constraint check (n > -1e-3 && n < 1E3);")]
    // As in C#, a double, which a whole number is computed with.
    [Arguments("n: Int; constraint check (n * 1e3 > 0);")]
    public async Task A_number_with_an_exponent_is_a_number_of_a_constraint(string member)
    {
        var ids = DiagnosticIds(
            $"module d;\nentity E {{ id: Int {{ constraint primary; }} {member} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("n: Double { constraint max(1e); }", "ORM001")]
    [Arguments("n: Double { constraint max(1.e3); }", "ORM001")]
    [Arguments("n: Double { constraint max(1e+); }", "ORM001")]
    [Arguments("n: Double { constraint max(1e400); }", "ORM058")]
    [Arguments("n: String { constraint max_length(1e2); }", "ORM118")]
    public async Task A_number_with_an_exponent_that_no_constraint_takes_is_refused(
        string member,
        string id
    )
    {
        var ids = DiagnosticIds(
            $"module d;\nentity E {{ id: Int {{ constraint primary; }} {member} }}"
        );

        await Assert.That(ids).Contains(id);
    }

    // Units are another matter: they never took one.
    [Test]
    [Arguments("query big() { from e in E where e.n > 1e3 select e }")]
    [Arguments("query big() { from e in E where e.n > -1e3 select e }")]
    [Arguments("mutation raise(id: Int) { update E e where e.id == id set { e.n = 1e3 } }")]
    public async Task A_number_with_an_exponent_is_still_no_value_of_a_unit(string unit)
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { id: Int { constraint primary; } n: Double; }\n" + unit
        );

        await Assert.That(ids).Contains("ORM001");
    }
}
