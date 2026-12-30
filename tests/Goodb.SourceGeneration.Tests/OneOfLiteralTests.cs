using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The build knows what <c>@one_of</c> lists, so a written value outside it is an error: it can neither be stored nor
/// be found.
/// </summary>
public sealed class OneOfLiteralTests
{
    private const string Schema = """
        module app

        scalar State extending String @one_of("Active", "Closed")

        entity User {
          id: Int @primary
          role: String @one_of("Admin", "Member")
          state: State
          mood: State?
          level: Int @one_of(-1, 1, 5)
          rate: Decimal @one_of(1.5, 2)
          day: Date @one_of("2026-01-01")
          code: String @postgres::column_type("citext") @one_of("abc")
          free: String
          team: Team?
        }

        entity Team { id: String @primary @one_of("red", "blue") }

        external entity Order { id: Int @primary; stage: String @one_of("New", "Paid") }
        """;

    [Test]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set { u.role = \"Boss\" } }")]
    [Arguments(
        "mutation m(id: Int) { update User u where u.id == id set { u.state = \"Actve\" } }"
    )]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set { u.level = 2 } }")]
    [Arguments(
        "mutation m(id: Int) { update User u where u.id == id set { u.team.id = \"green\" } }"
    )]
    [Arguments(
        "mutation m(id: Int, on: Bool) { update User u where u.id == id set { u.role = on ? \"Admin\" : \"Boss\" } }"
    )]
    [Arguments(
        "mutation m() { insert User u { u.id = 1; u.role = \"Boss\"; u.state = \"Active\"; u.level = 1; u.rate = 2; u.day = \"2026-01-01\"; u.code = \"abc\"; u.free = \"\" } }"
    )]
    [Arguments("query q() { from u in User where u.state == \"Actve\" select u }")]
    [Arguments("query q() { from u in User where \"Actve\" != u.state select u }")]
    [Arguments("query q() { from u in User where u.mood == \"Actve\" select u }")]
    [Arguments("query q() { from u in User where u.role in [\"Admin\", \"Boss\"] select u }")]
    [Arguments("query q() { from u in User where u.role not in [\"Boss\"] select u }")]
    [Arguments("query q() { from u in User where u.level == 2 select u }")]
    [Arguments("query q() { from u in User where u.rate == 3 select u }")]
    [Arguments("query q() { from u in User where u.day == \"2026-01-02\" select u }")]
    [Arguments("query q() { from u in User where u.team.id == \"green\" select u }")]
    [Arguments("query q() { from u in User let r = u.role; where r == \"Boss\" select u }")]
    [Arguments("query q() { from u in User select { boss = u.role == \"Boss\" } }")]
    [Arguments("mutation m() { delete User u where u.role == \"Boss\" }")]
    public async Task A_value_that_is_not_listed_is_an_error(string unit)
    {
        await Assert.That(Messages(unit)).Count().IsEqualTo(1);
        await Assert.That(Messages(unit)[0]).StartsWith("ORM425 ");
    }

    [Test]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set { u.role = 5 } }")]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set { u.level = \"two\" } }")]
    [Arguments("query q() { from u in User where u.role == 5 select u }")]
    public async Task A_value_of_another_type_is_refused_for_its_type_alone(string unit)
    {
        await Assert.That(Messages(unit)).Count().IsEqualTo(1);
        await Assert.That(Messages(unit)[0]).DoesNotStartWith("ORM425 ");
    }

    [Test]
    [Arguments("query q() { from u in User where u.role == \"Admin\" select u }")]
    [Arguments("query q() { from u in User where u.level == -1 || u.level == 5 select u }")]
    [Arguments("query q() { from u in User where u.rate == 1.50 || u.rate == 2.0 select u }")]
    [Arguments("query q() { from u in User where u.level < 3 select u }")]
    [Arguments("query q() { from u in User where u.role.ToLower() == \"admin\" select u }")]
    [Arguments("query q() { from u in User where u.role.Length == 2 select u }")]
    [Arguments(
        "query q() { from u in User where u.role != u.free && u.free == \"Boss\" select u }"
    )]
    [Arguments("query q(r: String) { from u in User where u.role == r select u }")]
    // What a comparison falls back to may be meant to match no row, and '??' is how a missing value is compared.
    [Arguments("query q(r: String?) { from u in User where u.role == (r ?? \"\") select u }")]
    [Arguments(
        "query q(on: Bool) { from u in User where u.role != (on ? \"Admin\" : \"none\") select u }"
    )]
    [Arguments("query q() { from u in User where (u.mood ?? \"none\") == \"none\" select u }")]
    [Arguments(
        "query q() { from u in User let m = u.mood ?? \"none\"; where m == \"none\" select u }"
    )]
    [Arguments("mutation m(id: Int) { update User u where u.id == id set { u.level += 2 } }")]
    // Nobody asks the table of an external entity for its constraints (049), so it may hold another value.
    [Arguments("query q() { from o in Order where o.stage == \"Legacy\" select o }")]
    [Arguments(
        "mutation m(id: Int) { update Order o where o.id == id set { o.stage = \"Legacy\" } }"
    )]
    // A column of another type may compare otherwise than the text does, as 'citext' without case.
    [Arguments("query q() { from u in User where u.code == \"ABC\" select u }")]
    public async Task A_value_that_may_be_one_of_them_is_accepted(string unit)
    {
        await Assert.That(Messages(unit)).IsEmpty();
    }

    [Test]
    public async Task The_error_lists_the_values_and_the_one_that_was_meant()
    {
        var mistake = Messages("query q() { from u in User where u.state == \"Actve\" select u }");
        var other = Messages("query q() { from u in User where u.role == \"Boss\" select u }");

        await Assert
            .That(mistake[0])
            .IsEqualTo(
                "ORM425 \"Actve\" is not among the values that '@one_of' lists for 'state': \"Active\", \"Closed\"; did you mean \"Active\"?"
            );

        await Assert
            .That(other[0])
            .IsEqualTo(
                "ORM425 \"Boss\" is not among the values that '@one_of' lists for 'role': \"Admin\", \"Member\""
            );
    }

    private static string[] Messages(string unit) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n" + unit))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)
                .Select(x =>
                    $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                ),
        ];
}
