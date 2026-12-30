using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 092: <c>value as Type</c> outside of a <c>Json</c>.</summary>
public sealed class ValueCastTests
{
    private const string Schema = """
        module app

        scalar Money extending Decimal
        scalar Quantity extending Int
        scalar Mail extending String @csharp("Sample.Email", converter: "Sample.EmailConverter")
        scalar Cents extending Int
        alias Amount = Decimal

        record Line {
          quantity: Quantity
        }

        session share: Quantity

        entity Part {
          id: Uuid @primary
          tiny: Byte
          small: Short
          whole: Int
          big: Long
          single: Float
          wide: Double
          exact: Decimal
          maybe: Int?
          code: String
          letter: Char
          flag: Bool
          at: DateTime
          day: Date
          price: Money
          quantity: Quantity
          mail: Mail
          payload: Json
          labels: Map<String, String>
          tags: Set<String>
          spare: Quantity?
          other: Quantity
          after: Quantity @default(0)
        }

        entity Box {
          number: Quantity @primary
          part: Part
          inside: Box?
        }
        """;

    [Test]
    [Arguments("p.tiny as Short", "short V")]
    [Arguments("p.tiny as Int", "int V")]
    [Arguments("p.small as Long", "long V")]
    [Arguments("p.small as Float", "float V")]
    [Arguments("p.whole as Long", "long V")]
    [Arguments("p.whole as Double", "double V")]
    [Arguments("p.whole as Decimal", "decimal V")]
    [Arguments("p.big as Decimal", "decimal V")]
    [Arguments("p.single as Double", "double V")]
    [Arguments("p.maybe as Decimal", "decimal? V")]
    [Arguments("p.whole as Amount", "decimal V")]
    [Arguments("p.small as String", "string V")]
    [Arguments("p.whole as String", "string V")]
    [Arguments("p.big as String", "string V")]
    [Arguments("p.maybe as String", "string? V")]
    [Arguments("p.id as String", "string V")]
    [Arguments("p.code as Byte", "byte? V")]
    [Arguments("p.code as Short", "short? V")]
    [Arguments("p.code as Int", "int? V")]
    [Arguments("p.code as Long", "long? V")]
    [Arguments("p.code as Float", "float? V")]
    [Arguments("p.code as Double", "double? V")]
    [Arguments("p.code as Decimal", "decimal? V")]
    [Arguments("p.code as Uuid", "global::System.Guid? V")]
    [Arguments("p.code as Bool", "bool? V")]
    [Arguments("p.code as Date", "global::System.DateOnly? V")]
    [Arguments("p.price as Decimal", "decimal V")]
    [Arguments("p.exact as Money", "decimal V")]
    [Arguments("p.quantity as Int", "int V")]
    [Arguments("(p.quantity as Int) as String", "string V")]
    [Arguments("p.mail as String", "string V")]
    [Arguments("p.code as Mail", "global::Sample.Email V")]
    [Arguments("(p.labels[\"k\"]) as Int", "int? V")]
    [Arguments("p.whole as Decimal / p.maybe", "decimal? V")]
    [Arguments("\"A-\" + (p.whole as String)", "string V")]
    public async Task A_value_takes_the_type_that_is_said(string value, string member)
    {
        var result = Run(Query(value));

        await Assert.That(result.Diagnostics).IsEmpty();

        var generated = string.Join("\n", result.GeneratedTrees.Select(x => x.ToString()));

        await Assert.That(generated).Contains(member);
    }

    [Test]
    [Arguments("p.big as Int", "Long")]
    [Arguments("p.exact as Int", "Decimal")]
    [Arguments("p.exact as Double", "Decimal")]
    [Arguments("p.wide as Decimal", "Double")]
    [Arguments("p.wide as Float", "Double")]
    [Arguments("p.whole as Float", "as Double")]
    [Arguments("p.big as Double", "as Decimal")]
    [Arguments("p.exact as String", "digits")]
    [Arguments("p.single as String", "digits")]
    [Arguments("p.wide as String", "digits")]
    [Arguments("p.tiny as String", "as Int) as String")]
    [Arguments("p.at as Date", "'(… in zone \"America/Sao_Paulo\").date'")]
    [Arguments("p.code as DateTime", "Uuid")]
    [Arguments("p.code as Char", "Uuid")]
    [Arguments("p.flag as String", "Bool")]
    [Arguments("p.day as String", "Date")]
    [Arguments("p.quantity as String", "as Int) as String")]
    [Arguments("p.quantity as Long", "as Int) as Long")]
    [Arguments("p.whole as Money", "as Decimal) as Money")]
    [Arguments("p.price as Quantity", "Money")]
    [Arguments("p.whole as Nothing", "Nothing")]
    public async Task What_may_lose_something_is_refused_and_told_what_to_write(
        string value,
        string told
    )
    {
        var diagnostics = Run(Query(value)).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM668"]);

        await Assert.That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture)).Contains(told);
    }

    [Test]
    [Arguments("p.whole as Int", "Int")]
    [Arguments("p.code as String", "String")]
    [Arguments("p.exact as Amount", "Decimal")]
    [Arguments("p.price as Money", "Money")]
    [Arguments("p.mail as Mail", "Mail")]
    [Arguments("(p.whole as Long) as Long", "Long")]
    public async Task A_cast_to_the_type_that_it_has_says_so(string value, string type)
    {
        var diagnostics = Run(Query(value)).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM669"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"'{type}'");
    }

    [Test]
    [Arguments("p.payload as String")]
    [Arguments("p.tags as String")]
    [Arguments("p.labels[\"k\"] as Int")]
    public async Task What_is_no_value_of_its_own_stays_ORM675(string value)
    {
        await Assert
            .That(Run(Query(value)).Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM675"]);
    }

    [Test]
    [Arguments(
        "entity Bad { id: Int @primary; n: Int; m: Int; rules { check(n as Decimal > m) } }"
    )]
    [Arguments("entity Bad { id: Int @primary; n: Int @check(n as Decimal > 0.5) }")]
    [Arguments(
        "entity Bad { id: Int @primary; n: Int; rules { index(id, where: n as Long == 1) } }"
    )]
    public async Task A_definition_takes_no_cast(string declaration)
    {
        var diagnostics = Run(declaration).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM674"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .DoesNotContain("Json");
    }

    [Test]
    public async Task A_division_by_a_zero_that_is_cast_is_refused_too()
    {
        var diagnostics = Run(Query("p.whole / (0 as Decimal)")).Diagnostics;

        await Assert.That(diagnostics).Count().IsEqualTo(1);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("division by zero");
    }

    // The name of a scalar goes with its value wherever that is one of those that were declared (092).
    [Test]
    [Arguments("from p in Part select p { id; v = (p.spare ?? p.other) as TYPE }")]
    [Arguments("from p in Part select p { id; v = (p.spare ?? 0) as TYPE }")]
    [Arguments("from p in Part select p { id; v = (p.flag ? p.quantity : p.other) as TYPE }")]
    [Arguments("from p in Part let q = p.quantity select p { id; v = q as TYPE }")]
    [Arguments("select { v = max(from p in Part select p.quantity) as TYPE }")]
    [Arguments(
        "from p in Part group p by p.flag into g select { g.flag; v = max(from x in g select x.quantity) as TYPE }"
    )]
    [Arguments("from p in Part group p by p.quantity into g select { v = g.quantity as TYPE }")]
    [Arguments("from b in Box select b { number; v = b.inside.number as TYPE }")]
    [Arguments("from b in Box select b { number; v = b.part.quantity as TYPE }")]
    [Arguments("from p in Part select p { id; v = session::share as TYPE }")]
    [Arguments("from p in Part select p { id; v = given as TYPE }")]
    public async Task A_scalar_keeps_its_name_and_goes_to_its_base_alone(string body)
    {
        string Unit(string type) => $"query q(given: Quantity) {{ {body.Replace("TYPE", type)} }}";

        await Assert
            .That(
                Run(Unit("Int")).Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            )
            .IsEmpty();
        await Assert.That(Run(Unit("Cents")).Diagnostics.Select(x => x.Id)).Contains("ORM668");
        await Assert.That(Run(Unit("Quantity")).Diagnostics.Select(x => x.Id)).Contains("ORM669");
    }

    [Test]
    public async Task What_a_binding_holds_keeps_the_name_of_its_scalar()
    {
        string Unit(string type) =>
            $$"""
                mutation m(id: Uuid) {
                  with held = (update Part p where p.id == id set { p.whole = 1 } returning p.quantity)
                  update Part p where p.id == id set { p.whole = held as {{type}} }
                }
                """;

        await Assert.That(Run(Unit("Int")).Diagnostics.Select(x => x.Id)).DoesNotContain("ORM669");
        await Assert.That(Run(Unit("Cents")).Diagnostics.Select(x => x.Id)).Contains("ORM668");
    }

    [Test]
    public async Task A_member_of_a_record_keeps_the_name_of_its_scalar()
    {
        string Unit(string type) =>
            $$"""
                mutation m(id: Uuid, line: Line) {
                  update Part p where p.id == id set { p.whole = line.quantity as {{type}} }
                }
                """;

        await Assert
            .That(
                Run(Unit("Int")).Diagnostics.Select(x => x.GetMessage(CultureInfo.InvariantCulture))
            )
            .IsEmpty();

        await Assert.That(Run(Unit("Cents")).Diagnostics.Select(x => x.Id)).Contains("ORM668");
    }

    [Test]
    public async Task A_cast_reads_in_every_clause_and_in_a_mutation()
    {
        var result = Run(
            """
            query q(text: String, number: Int, missing: Int?) {
              from p in Part
              let read = p.code as Int
              where read is not null && p.whole as String == text && (p.code as Int ?? 0) > number
              order by p.code as Decimal descending
              select p { id; read = read; given = number as Decimal; absent = missing as Decimal }
            }

            query of_let() {
              from p in Part
              let price = p.price
              select p { id; plain = price as Decimal }
            }

            mutation m(id: Uuid, number: Int) {
              update Part p where p.id == id && p.code as Int == number
              set { p.exact = p.whole as Decimal / 3; p.code = number as String }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    private static string Query(string value) =>
        $$"""query q() { from p in Part select p { id; v = {{value}} } }""";

    private static GeneratorDriverRunResult Run(string body) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Schema + "\n\n" + body))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
