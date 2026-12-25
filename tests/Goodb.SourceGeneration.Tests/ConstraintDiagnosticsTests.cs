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
        var ids = DiagnosticIds("module d;\nentity E { @primary id: Uuid; @bogus a: String; }");
        await Assert.That(ids).Contains("ORM106");
    }

    [Test]
    public async Task Type_incompatible_constraint_reports_ORM030()
    {
        // max_length on an int member.
        var ids = DiagnosticIds(
            "module d;\nentity E { @primary id: Uuid; @max_length(5) n: Int; }"
        );
        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Entity_constraint_unknown_member_reports_ORM031()
    {
        var ids = DiagnosticIds(
            "module d;\n@unique(a, ghost) entity E { @primary id: Uuid; a: String; }"
        );
        await Assert.That(ids).Contains("ORM031");
    }

    [Test]
    [Arguments("", "@primary a: Int; @primary b: Int;", "ORM036")]
    [Arguments("@primary(b)", "@primary a: Int; b: Int;", "ORM036")]
    [Arguments("@primary(a) @primary(b)", "a: Int; b: Int;", "ORM107")]
    [Arguments("@primary(a)", "@primary a: Int;", "ORM036")]
    public async Task A_second_primary_key_is_refused(string ofTheEntity, string members, string id)
    {
        var ids = DiagnosticIds($$"""module d; {{ofTheEntity}} entity E { {{members}} }""");

        await Assert.That(ids).Contains(id);
    }

    [Test]
    [Arguments("", "@primary a: Int;")]
    [Arguments("@primary(a, b)", "a: Int; b: Int;")]
    public async Task One_primary_key_is_accepted(string ofTheEntity, string members)
    {
        var ids = DiagnosticIds($$"""module d; {{ofTheEntity}} entity E { {{members}} }""");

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
            $$"""module d; entity E { @primary id: Int; @min(0, name: "{{name}}{{first}}") @max(9, name: "{{name}}{{second}}") a: Int; }"""
        );

        await Assert.That(ids.Contains("ORM032")).IsEqualTo(duplicate);
    }

    [Test]
    [Arguments(
        "first_member_whose_column_is_cut_by_postgres_to_the_name_of_another_one_1: Int; first_member_whose_column_is_cut_by_postgres_to_the_name_of_another_one_2: Int;"
    )]
    [Arguments("owner: E?; @column(\"owner_id\") holder: Int?;")]
    public async Task Members_that_are_one_column_report_ORM013(string members)
    {
        var ids = DiagnosticIds($$"""module d; entity E { @primary id: Int; {{members}} }""");

        await Assert.That(ids).Contains("ORM013");
    }

    // The key of the reference is a C# member of that name too, which is what is reported.
    [Test]
    public async Task A_member_named_like_the_key_of_a_reference_is_refused()
    {
        var ids = DiagnosticIds(
            """module d; entity E { @primary id: Int; owner: E?; owner_id: Int?; }"""
        );

        await Assert.That(ids).IsEquivalentTo(["ORM028"]);
    }

    [Test]
    public async Task Entities_whose_tables_are_one_name_once_cut_report_ORM013()
    {
        var name = "An" + new string('a', 70);

        var ids = DiagnosticIds(
            $$"""module d; entity {{name}}b { @primary id: Int; } entity {{name}}c { @primary id: Int; }"""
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
            $$"""module d; entity E { @primary id: Int; @{{constraint}} at: {{type}}; }"""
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
            $$"""module d; entity E { @primary id: Int; @concurrency version: {{type}}; }"""
        );

        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Two_entities_of_one_written_table_name_report_one_ORM013()
    {
        var ids = DiagnosticIds(
            """module d; entity UserA { @primary id: Int; } entity User_a { @primary id: Int; }"""
        );

        await Assert.That(ids.Count(x => x == "ORM013")).IsEqualTo(1);
    }

    // An allowed value that the column cannot hold is refused, as 'n in […]' is in a check.
    [Test]
    [Arguments("@one_of(1, 2.5) n: Int;")]
    [Arguments("@one_of(1e1) n: Long;")]
    [Arguments("@one_of(1, 300) n: Byte;")]
    [Arguments("@one_of(40000) n: Short?;")]
    [Arguments("@one_of(3000000000) n: Int;")]
    public async Task A_value_of_one_of_that_an_integer_cannot_hold_reports_ORM058(string member)
    {
        var ids = DiagnosticIds($"module d; entity E {{ @primary id: Int; {member} }}");

        await Assert.That(ids).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("@one_of(-1, 2) n: Int;")]
    [Arguments("@one_of(0, 255) n: Byte;")]
    [Arguments("@one_of(1, 2.5) n: Double;")]
    [Arguments("@one_of(1, 2.5) n: Decimal;")]
    [Arguments("@max(2.5) n: Int;")]
    public async Task A_value_or_a_bound_that_the_member_compares_with_is_taken(string member)
    {
        var ids = DiagnosticIds($"module d; entity E {{ @primary id: Int; {member} }}");

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    public async Task A_value_of_one_of_of_more_than_one_character_is_refused_for_a_Char()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity E { @primary id: Int; @one_of(\"ab\") c: Char; }"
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
            "module d;\n@min_length(1) scalar Bad extending Nope;\nentity E { @primary id: Uuid; }"
        );
        await Assert.That(ids).Contains("ORM033");
    }

    [Test]
    public async Task Inheritance_duplicate_member_reports_ORM034()
    {
        var ids = DiagnosticIds(
            "module d;\nabstract entity A { x: Int; }\nentity B extending A { @primary id: Uuid; x: Int; }"
        );
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Unknown_base_reports_ORM034()
    {
        var ids = DiagnosticIds("module d;\nentity B extending Ghost { @primary id: Uuid; }");
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Duplicate_as_name_reports_ORM032()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { @primary id: Uuid; @unique(name: \"dup\") a: String; @unique(name: \"dup\") b: String; }"
        );
        await Assert.That(ids).Contains("ORM032");
    }

    [Test]
    public async Task Unknown_annotation_reports_ORM106()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { @primary id: Uuid; @foo(\"x\") a: String; }"
        );
        await Assert.That(ids).Contains("ORM106");
    }

    [Test]
    [Arguments("", "@max(1e3) n: Double;")]
    [Arguments("", "@range(-1.5E+3, 2.5e-3) n: Double;")]
    [Arguments("", "@one_of(-1e1, 2E2) n: Double;")]
    [Arguments("@check(n > -1e-3 && n < 1E3)", "n: Float;")]
    // As in C#, a double, which a whole number is computed with.
    [Arguments("@check(n * 1e3 > 0)", "n: Int;")]
    public async Task A_number_with_an_exponent_is_a_number_of_a_constraint(
        string annotation,
        string member
    )
    {
        var ids = DiagnosticIds(
            $"module d;\n{annotation} entity E {{ @primary id: Int; {member} }}"
        );

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("@max(1e) n: Double;", "ORM001")]
    [Arguments("@max(1.e3) n: Double;", "ORM001")]
    [Arguments("@max(1e+) n: Double;", "ORM001")]
    [Arguments("@max(1e400) n: Double;", "ORM058")]
    [Arguments("@max_length(1e2) n: String;", "ORM118")]
    public async Task A_number_with_an_exponent_that_no_constraint_takes_is_refused(
        string member,
        string id
    )
    {
        var ids = DiagnosticIds($"module d;\nentity E {{ @primary id: Int; {member} }}");

        await Assert.That(ids).Contains(id);
    }

    // Units are another matter: they never took one.
    [Test]
    [Arguments("query big() { from e in E where e.n > 1e3 select e }")]
    [Arguments("query big() { from e in E where e.n > -1e3 select e }")]
    [Arguments("mutation raise(id: Int) { update E e where e.id == id set { e.n = 1e3 } }")]
    public async Task A_number_with_an_exponent_is_still_no_value_of_a_unit(string unit)
    {
        var ids = DiagnosticIds("module d;\nentity E { @primary id: Int; n: Double; }\n" + unit);

        await Assert.That(ids).Contains("ORM001");
    }
}
