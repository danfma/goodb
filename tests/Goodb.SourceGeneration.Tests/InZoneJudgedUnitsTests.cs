using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Feature 093: the SQL has no guard over a zone that a parameter or a value of the session gives, so every form of unit
/// has to judge it before its first statement. A form that forgets would send <c>-03:00</c>, which PostgreSQL reads
/// with the sign the other way round.
/// </summary>
public sealed class InZoneJudgedUnitsTests
{
    // {P} is where the parameter of the zone is declared, and {Z} the zone.
    private static readonly IReadOnlyDictionary<string, string> Units = new Dictionary<
        string,
        string
    >
    {
        ["list"] =
            "query run({P}) { from s in Sale where (s.sold_at in zone {Z}).year == 1 select s }",
        ["stream"] =
            "stream query run({P}) { from s in Sale where (s.sold_at in zone {Z}).year == 1 select s }",
        ["one row"] =
            "query run({P}) { from s in Sale where s.id == 1 take 1 select { at = s.sold_at in zone {Z} } }",
        ["count without from"] =
            "query run({P}) { select { total = count(from s in Sale where (s.sold_at in zone {Z}).year == 1 select s) } }",
        ["aggregate without from"] =
            "query run({P}) { select { latest = max(from s in Sale select s.sold_at in zone {Z}) } }",
        ["group"] =
            "query run({P}) { from s in Sale group s by day = (s.sold_at in zone {Z}).date into g order by g.day select { g.day; n = count(g) } }",
        ["subquery of a shape"] =
            "query run({P}) { from s in Sale select { s.id; logs = (from l in Log where l.at == s.sold_at in zone {Z} select { l.id }) } }",
        ["policy"] =
            "query run({P}) { from n in Note where (n.sold_at in zone {Z}).year == 1 select n }",
        ["unit of a group"] =
            "group reports { query run({P}) { from s in Sale where (s.sold_at in zone {Z}).year == 1 select s } }",
        ["insert"] =
            "mutation run({P}, moment: DateTime) { insert Log l { l.id = 1; l.at = moment in zone {Z} } }",
        ["insert returning"] =
            "mutation run({P}, moment: DateTime) { insert Log l { l.id = 1; l.at = moment in zone {Z} } returning l }",
        ["insert or update"] =
            "mutation run({P}, moment: DateTime) { insert Log l matched by l.id { l.id = 1; l.at = moment in zone \"UTC\" } else update { l.at = moment in zone {Z} } }",
        ["insert or keep"] =
            "mutation run({P}, moment: DateTime) { insert Log l matched by l.id { l.id = 1; l.at = moment in zone {Z} } else keep returning l }",
        ["update or insert"] =
            "mutation run({P}, moment: DateTime) { update Log l matched by l.id == 1 { l.at = moment in zone {Z} } else insert { l.at = moment in zone {Z} } }",
        ["insert of a list"] =
            "mutation run({P}, rows: List<Row>) { insert Log l from row in rows { l.id = row.id; l.at = row.moment in zone {Z} } }",
        ["insert of a list in its order"] =
            "mutation run({P}, rows: List<Row>) { insert Log l from row in rows { l.id = row.id; l.at = row.moment in zone {Z} } returning l order by row }",
        ["insert or keep of a list"] =
            "mutation run({P}, rows: List<Row>) { insert Log l from row in rows matched by l.id { l.id = row.id; l.at = row.moment in zone {Z} } else keep returning l }",
        ["insert or update of a list"] =
            "mutation run({P}, moment: DateTime, rows: List<Row>) { insert Log l from row in rows matched by l.id { l.id = row.id; l.at = row.moment in zone {Z} } else update { l.at = moment in zone {Z} } }",
        ["update"] =
            "mutation run({P}, moment: DateTime) { update Log l where l.at == moment in zone {Z} set { l.tz = null } }",
        ["update returning"] =
            "mutation run({P}, moment: DateTime) { update Log l where l.id == 1 set { l.at = moment in zone {Z} } returning l }",
        ["update with take"] =
            "mutation run({P}, moment: DateTime) { update Log l where l.at < moment in zone {Z} order by l.id take 1 set { l.tz = null } }",
        ["delete"] =
            "mutation run({P}, moment: DateTime) { delete Log l where l.at == moment in zone {Z} }",
        ["several statements"] =
            "mutation run({P}, moment: DateTime) { delete Log l where l.id == 2; delete Log l where l.at == moment in zone {Z} }",
        ["atomic"] =
            "mutation run({P}, moment: DateTime) { atomic { delete Log l where l.id == 2; delete Log l where l.at == moment in zone {Z} } }",
        ["checkpoint"] =
            "mutation run({P}, moment: DateTime) { atomic(mode: \"checkpoint\") { delete Log l where l.at == moment in zone {Z} } }",
        ["with"] =
            "mutation run({P}, moment: DateTime) { with first = (insert Log l { l.id = 1; l.at = moment in zone \"UTC\" } returning l.id); delete Log l where l.id == first && l.at == moment in zone {Z} }",
        ["inside with"] =
            "mutation run({P}, moment: DateTime) { with first = (insert Log l { l.id = 1; l.at = moment in zone {Z} } returning l.id); delete Log l where l.id == first }",
        ["a collection with a table"] =
            "mutation run({P}, moment: DateTime) { update Log l where l.at == moment in zone {Z} set { l.notes += \"seen\" } }",
        ["mutation of a group"] =
            "group reports { mutation run({P}, moment: DateTime) { delete Log l where l.at == moment in zone {Z} } }",
    };

    // What is built to be sent, or what opens a transaction.
    private static readonly string[] Sends =
    [
        "PreparedStatement",
        "TransactionAsync(",
        "StatementBatch",
    ];

    public static IEnumerable<string> Forms() => Units.Keys;

    [Test]
    [MethodDataSource(nameof(Forms))]
    public async Task A_parameter_is_judged_before_the_first_statement(string form) =>
        await AssertJudged(Units[form].Replace("{P}", "tz: String"), "tz", "tz");

    [Test]
    [MethodDataSource(nameof(Forms))]
    public async Task A_value_of_the_session_is_judged_before_the_first_statement(string form) =>
        await AssertJudged(
            Units[form].Replace("({P}, ", "(").Replace("({P})", "()"),
            "session::tz",
            "__appSessionValues.Tz"
        );

    [Test]
    public async Task A_parameter_of_an_optional_filter_is_judged() =>
        await AssertJudged(
            "query run(tz: optional String) { from s in Sale where (s.sold_at in zone tz).year == 1 when tz select s }",
            "tz",
            "tz"
        );

    [Test]
    public async Task A_value_of_the_session_in_an_optional_filter_is_judged() =>
        await AssertJudged(
            "query run(year: optional Int) { from s in Sale where (s.sold_at in zone {Z}).year == year when year select s }",
            "session::tz",
            "__appSessionValues.Tz"
        );

    [Test]
    public async Task A_member_of_a_record_is_judged() =>
        await AssertJudged(
            "mutation run(row: Row) { insert Log l { l.id = row.id; l.at = row.moment in zone {Z} } }",
            "row.zone",
            "row.Zone"
        );

    // A value of an item of a list, or of an earlier statement, is no value that the method holds by itself.
    [Test]
    [Arguments(
        "mutation run(rows: List<Row>) { insert Log l from row in rows { l.id = row.id; l.at = row.moment in zone row.zone } }"
    )]
    [Arguments(
        "mutation run(moment: DateTime) { with found = (update Log l where l.id == 1 set { l.tz = \"UTC\" } returning l.tz); delete Log l where l.at == moment in zone found }"
    )]
    public async Task A_zone_that_the_method_does_not_judge_is_guarded_in_the_SQL(string unit)
    {
        var result = Run(unit);

        await Assert.That(Errors(result)).IsEmpty();
        await Assert.That(CompileErrors(unit)).IsEmpty();
        await Assert.That(Text(result)).Contains("AT TIME ZONE CASE WHEN ");
    }

    private static async Task AssertJudged(string unit, string zone, string judged)
    {
        var result = Run(unit.Replace("{Z}", zone));

        await Assert.That(Errors(result)).IsEmpty();
        await Assert.That(CompileErrors(unit.Replace("{Z}", zone))).IsEmpty();

        var text = Text(result);
        var start = text.IndexOf(" Run(", StringComparison.Ordinal);

        await Assert.That(start).IsGreaterThanOrEqualTo(0);

        var method = text.Substring(start);
        var require = method.IndexOf(
            "Mapping.TimeZoneName.Require(" + judged + ");",
            StringComparison.Ordinal
        );

        var sent = Sends
            .Select(x => method.IndexOf(x, StringComparison.Ordinal))
            .Where(x => x >= 0)
            .DefaultIfEmpty(-1)
            .Min();

        await Assert.That(text).Contains("AT TIME ZONE ");
        await Assert.That(require).IsGreaterThanOrEqualTo(0);
        await Assert.That(sent).IsGreaterThan(require);
    }

    private static IEnumerable<string> Errors(GeneratorDriverRunResult result) =>
        result
            .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
            .Select(x => x.ToString());

    private static string Text(GeneratorDriverRunResult result) =>
        string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

    private static IEnumerable<string> CompileErrors(string unit) =>
        GeneratedCodeCompilation.Errors(Source(unit), string.Empty).Select(x => x.ToString());

    private static GeneratorDriverRunResult Run(string unit) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Source(unit)))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

    private static string Source(string unit) =>
        $$"""
            module app

            session tz: String

            record Row { id: Int; moment: DateTime; zone: String }

            entity Sale { id: Int @primary; sold_at: DateTime }

            entity Log {
              id: Int @primary
              at: LocalDateTime
              tz: String?
              notes: List<String>(table: "log_notes")
            }

            entity Note {
              id: Int @primary
              owner: String
              sold_at: DateTime
              rules { postgres::policy(owner == session::tz) }
            }

            {{unit}}
            """;
}
