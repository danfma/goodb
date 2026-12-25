using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// Outside 'declare', a column takes a type that holds every value it has (031, "Members").
public sealed class NarrowingTests
{
    private const string Shop = """
        create module shop;

        create entity Tag {
          @primary id: String;
        }

        create entity Item {
          @primary id: Int;
          x: String;
          n: Long?;
          tag: Tag?;
        }
        """;

    [Test]
    [Arguments(
        "alter entity Item { alter x: Int; }",
        "(1,33): Item.x does not widen from String to Int; write it with 'declare'."
    )]
    [Arguments(
        "alter entity Item { alter n: Int?; }",
        "(1,33): Item.n does not widen from Long to Int; write it with 'declare'."
    )]
    [Arguments(
        "alter entity Item { alter tag: Int?; }",
        "(1,33): Item.tag does not widen from String to Int; write it with 'declare'."
    )]
    [Arguments(
        "create entity Other { @primary id: Int; }\nalter entity Item { alter n: Other?; }",
        "(2,21): Item.n does not widen from Long to Int; write it with 'declare'."
    )]
    public async Task A_type_that_does_not_widen_is_refused(string migration, string said)
    {
        await Assert.That(Replayed.Said(Shop, "module shop;" + migration)).Contains(said);
    }

    [Test]
    public async Task A_kept_column_does_not_come_back_narrower()
    {
        var said = Replayed.Said(
            Shop,
            "module shop;\nalter entity Item { keep x; }",
            "module shop;\nalter entity Item { restore x: Int = 0; }"
        );

        await Assert
            .That(said)
            .Contains("(2,21): Item.x does not widen from String to Int; write it with 'declare'.");
    }

    [Test]
    [Arguments("alter entity Item { alter n: Decimal?; }")]
    [Arguments("alter entity Item { alter tag: String?; }")]
    [Arguments("declare { alter entity Item { alter x: Int; } } run { sql { SELECT 1 } }")]
    public async Task A_widening_and_a_change_in_declare_are_taken(string migration)
    {
        await Assert.That(Replayed.Said(Shop, "module shop;" + migration)).IsEqualTo("");
    }
}
