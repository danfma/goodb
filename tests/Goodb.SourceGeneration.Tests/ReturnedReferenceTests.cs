using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>returning</c> takes of a reference what the row holds of it, and refuses the rest (#418).</summary>
public sealed class ReturnedReferenceTests
{
    private const string Schema = """
        entity Region { id: Int @primary; name: String }
        entity Shop { id: Int @primary; code: String @unique; name: String; region: Region }
        entity Slot { tenant: Int; row: Int; seat: Int; rules { primary(tenant, row, seat) } }
        entity Order {
          id: Int @primary; tenant: Int; total: Int; shop: Shop; back: Shop?; named: Shop by (code)
          slot: Slot by (tenant shared, row, seat); spare: Slot? by (tenant shared, row, seat)
        }

        """;

    private static string[] Diagnostics(string returning) =>
        UnitRun.Diagnostics(
            Schema
                + $"mutation m() {{ update Order o where o.id == 1 set {{ o.total = 1 }} returning {returning} }}"
        );

    private static string[] WithBinding(string returning, string next) =>
        UnitRun.Diagnostics(
            Schema
                + $"mutation m() {{ atomic {{\n with s = (update Order o where o.id == 1 set {{ o.total = 1 }} returning {returning})\n {next}\n }} }}"
        );

    [Test]
    [Arguments("o.shop")]
    [Arguments("o.shop.id")]
    [Arguments("o.back.id")]
    [Arguments("o.named.code")]
    [Arguments("o.spare.tenant")]
    [Arguments("one o.shop.id")]
    [Arguments("one { o.back; o.spare.tenant }")]
    [Arguments("{ o.shop.id; o.total }")]
    [Arguments("{ o.slot; o.spare; o.named; o.back; o.shop; o.id }")]
    public async Task What_the_row_holds_of_a_reference_is_taken(string returning) =>
        await Assert.That(Diagnostics(returning)).IsEmpty();

    [Test]
    [Arguments("o.shop.name", "o.shop.name", "o.shop")]
    [Arguments("{ o.back.name; o.id }", "o.back.name", "o.back")]
    [Arguments("o.shop.region", "o.shop.region", "o.shop")]
    [Arguments("one o.shop.region.id", "o.shop.region.id", "o.shop")]
    public async Task What_needs_the_other_row_is_refused_with_the_way_to_read_it(
        string returning,
        string written,
        string key
    ) =>
        await Assert
            .That(Diagnostics(returning).Single())
            .IsEqualTo(
                $"ORM065 '{written}': '{written}' is not in the row that 'returning' gives, which holds of a reference its key alone, as '{key}'; read it in a query"
            );

    // A 'select' of the two is refused too: a part has in C# the name that it has in the other entity.
    [Test]
    public async Task Two_parts_of_one_name_are_told_to_return_the_reference()
    {
        await Assert
            .That(Diagnostics("{ o.shop.id; o.id }").Single())
            .Contains("is declared twice as 'Id' in C#")
            .And.Contains("return the reference, as 'o.shop'");

        await Assert.That(Diagnostics("{ o.total; o.total }").Single()).Contains("list it once");
    }

    [Test]
    [Arguments("{ o.nope; o.total }", "nope", "Order")]
    [Arguments("o.shop.nope", "nope", "Shop")]
    public async Task A_name_that_is_none_is_told_as_one(
        string returning,
        string name,
        string entity
    ) =>
        await Assert
            .That(Diagnostics(returning).Single())
            .IsEqualTo(
                $"ORM011 '{name}': 'm' references unknown member '{name}' of entity '{entity}'"
            );

    [Test]
    [Arguments("one o.back")]
    [Arguments("one o.back.id")]
    [Arguments("one o.spare.tenant")]
    public async Task An_optional_one_alone_cannot_tell_a_missing_row(string returning) =>
        await Assert
            .That(Diagnostics(returning).Single())
            .Contains($"write 'returning one {{ {returning.Replace("one ", "")} }}'");

    [Test]
    public async Task A_binding_takes_no_key_that_is_not_the_primary_one()
    {
        var refused = WithBinding("one o.named", "delete Order o where o.total == 1");

        await Assert
            .That(refused.Single())
            .Contains("to a key that is not the primary one")
            .And.Contains("write 'returning one o.named.code'");
    }

    [Test]
    public async Task A_key_that_may_be_missing_is_told_so()
    {
        var refused = WithBinding(
            "one o.back",
            "update Order o where o.id == 2 set { o.shop = s }"
        );

        await Assert.That(refused.Single()).Contains("the primary key of 'Shop' ('ShopKey?')");
    }

    [Test]
    [Arguments("query q() { from o in Order where o.id == 1 select { o.total } .id }")]
    [Arguments("query q() { from o in Order order by o.id take 1 .id select o }")]
    public async Task A_dot_after_something_is_no_leading_dot(string unit)
    {
        var diagnostics = UnitRun.Diagnostics(Schema + unit);

        await Assert.That(diagnostics).IsNotEmpty();
        await Assert.That(string.Join("\n", diagnostics)).DoesNotContain("leading-dot");
    }

    [Test]
    public async Task A_leading_dot_is_told_as_one() =>
        await Assert
            .That(
                UnitRun
                    .Diagnostics(Schema + "query q() { from o in Order where .id == 1 select o }")
                    .Single()
            )
            .Contains("leading-dot");
}
