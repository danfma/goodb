using System.Diagnostics;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: what the validator refuses is not offered.
public sealed class CompletionRuleTests
{
    private const string Stock = """
        module shop

        entity Item {
            id: Int @primary @generated
            code: String @unique
            label: String
            note: String?
            version: Int @concurrency
            stamp: DateTime @default(std::now())
        }

        """;

    [Test]
    public async Task Only_what_another_fills_is_overwritten_and_only_in_an_insert()
    {
        var inInsert = Labels("mutation m() { insert Item i { overwrite | } }");
        var inUpdate = Labels("mutation m() { update Item i where i.id == 1 set { overwrite | } }");

        await Assert.That(inInsert).Contains("i.id").And.Contains("i.version");
        await Assert.That(inInsert).DoesNotContain("i.stamp").And.DoesNotContain("i.label");
        await Assert.That(inUpdate).IsEmpty();
    }

    [Test]
    public async Task The_update_of_a_conflict_is_not_offered_its_key()
    {
        var labels = Labels(
            "mutation m() { insert Item i matched by i.code { i.code = \"a\"; i.label = \"b\" } else update { | } }"
        );

        await Assert.That(labels).Contains("i.label");
        await Assert.That(labels).DoesNotContain("i.code");
    }

    [Test]
    public async Task A_key_that_the_database_chooses_is_no_conflict_unless_it_is_overwritten()
    {
        var chosen = Labels(
            "mutation m() { insert Item i matched by | { i.code = \"a\" } else discard }"
        );

        var written = Labels(
            "mutation m() { insert Item i matched by | { overwrite i.id = 1 i.code = \"a\" } else discard }"
        );

        await Assert.That(chosen).Contains("i.code");
        await Assert.That(chosen).DoesNotContain("i.id").And.DoesNotContain("i.label");
        await Assert.That(written).Contains("i.id");
    }

    [Test]
    [Arguments("mutation m() { delete Item i where i.id == 1 returning i.| }")]
    [Arguments("mutation m() { atomic { delete Item i where i.id == 1 returning i.| } }")]
    [Arguments("mutation m() { delete Item i where i.id == 1 returning i.no| }")]
    [Arguments(
        "mutation m() { update Item i where i.id == 1 set { i.label = \"a\" } returning i.| }"
    )]
    [Arguments(
        "mutation m() { insert Item i matched by i.code { i.code = \"a\"; i.label = \"b\" } else discard returning i.| }"
    )]
    public async Task An_optional_member_alone_is_not_offered_where_there_may_be_no_row(
        string mutation
    )
    {
        var labels = Labels(mutation);

        await Assert.That(labels).Contains("label");
        await Assert.That(labels).DoesNotContain("note");
    }

    [Test]
    [Arguments("mutation m() { delete Item i where i.id == 1 returning { i.| } }")]
    [Arguments("mutation m() { insert Item i { i.code = \"a\"; i.label = \"b\" } returning i.| }")]
    [Arguments(
        "mutation m() { with gone = (delete Item i where i.id == 1 returning i.|); insert Item j { j.code = \"a\"; j.label = \"b\" } }"
    )]
    [Arguments(
        "mutation m() { with gone = atomic { delete Item i where i.id == 1 returning i.| }; insert Item j { j.code = \"a\"; j.label = \"b\" } }"
    )]
    [Arguments(
        "mutation m() { delete Item i where i.id == 1 returning i.| insert Item j { j.code = \"a\"; j.label = \"b\" } }"
    )]
    [Arguments(
        "mutation m() { atomic { delete Item i where i.id == 1 returning i.| }; insert Item j { j.code = \"a\"; j.label = \"b\" } }"
    )]
    public async Task An_optional_member_is_offered_where_it_can_be_told_from_no_row(
        string mutation
    )
    {
        await Assert.That(Labels(mutation)).Contains("note");
    }

    [Test]
    public async Task Empty_returning_braces_offer_row_members_at_cursor()
    {
        var labels = Labels("mutation m() { delete Item i where i.id == 1 returning { | } }");

        await Assert.That(labels).Contains("i.label").And.Contains("i.note");
    }

    [Test]
    public async Task A_string_that_ends_in_an_escaped_quote_is_not_closed()
    {
        var labels = Labels("query q() { from i in Item where i.label == \"a\\\"|");

        await Assert.That(labels).IsEmpty();
    }

    // Each name is of two of the one before it, which would be walked again at every use.
    [Test]
    public async Task A_long_chain_of_lets_is_typed_at_once()
    {
        var lets = string.Join(
            " ",
            Enumerable.Range(1, 40).Select(x => $"let a{x} = a{x - 1} + a{x - 1}")
        );
        var watch = Stopwatch.StartNew();

        var labels = Labels(
            "query q() { from i in Item let a0 = a9 " + lets + " where a40.| select i }"
        );

        await Assert.That(labels).IsEmpty();
        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
    }

    [Test]
    public async Task A_collection_of_values_is_offered_only_the_scalars_that_it_holds()
    {
        var elements = Declared("entity A { id: Int @primary; m: Set<|> }");
        var members = Declared("entity A { id: Int @primary; m: |; }");

        await Assert.That(elements).Contains("Plain").And.Contains("PlainAlias");
        await Assert.That(elements).DoesNotContain("Code").And.DoesNotContain("Raw");
        await Assert.That(elements).DoesNotContain("CodeAlias");
        await Assert.That(members).Contains("Code").And.Contains("Raw");
    }

    // It is a member of the entities that keys them, which may be of any type.
    // An alias is offered every scalar of its module: only where it is used says what it may be.
    [Test]
    [Arguments("entity A { id: Int @primary; m: Map<|, Item> }")]
    [Arguments("alias M = Map<|, Item>;")]
    public async Task The_key_of_a_map_of_entities_is_of_any_scalar(string declaration)
    {
        var keys = Declared(declaration);

        await Assert.That(keys).Contains("Code").And.Contains("Decimal");
        await Assert.That(keys).DoesNotContain("Json");
    }

    [Test]
    public async Task A_map_of_entities_is_not_keyed_by_a_scalar_of_json()
    {
        var keys = Declared("entity A { id: Int @primary; m: Map<|, Item> }");

        await Assert.That(keys).DoesNotContain("Raw");
    }

    [Test]
    [Arguments("function f(v: |): Int = postgres::;f($v);")]
    [Arguments("query q(v: |) { from i in Item select i }")]
    public async Task A_parameter_takes_the_alias_of_a_collection_of_values_only(string declaration)
    {
        var types = Asked.Labels(
            "module shop\nalias Tags = Set<String>\nalias Items = Set<Item>\n" + declaration,
            Stock
        );

        await Assert.That(types).Contains("Tags").And.DoesNotContain("Items");
    }

    [Test]
    public async Task The_key_of_a_map_that_a_function_takes_is_a_type_of_keys()
    {
        var keys = Declared("function f(v: Map<|, Int>): Int = postgres::;f($v);");

        await Assert.That(keys).Contains("String").And.DoesNotContain("Decimal");
    }

    [Test]
    public async Task A_collection_in_an_alias_holds_no_collection()
    {
        var elements = Declared("alias X = Set<|>;");

        await Assert.That(elements).Contains("String");
        await Assert.That(elements).DoesNotContain("Set").And.DoesNotContain("Map");
    }

    [Test]
    public async Task A_conflict_key_goes_on_only_with_the_members_of_one_of_the_keys()
    {
        const string twoKeys = """
            module shop

            entity Pair {
                id: Int @primary
                a: String
                b: String
                c: String @unique

                rules {
                  unique(a, b)
                }
            }

            """;

        var labels = Asked.Labels(
            "module shop\nmutation m() { insert Pair p matched by p.a, | { p.a = \"a\" } else discard }",
            twoKeys
        );

        await Assert.That(labels).Contains("p.b").And.DoesNotContain("p.c");
    }

    // Its expression is what it says, so it is written with the place for it.
    [Test]
    public async Task A_check_of_a_member_is_offered_with_its_arguments()
    {
        var check = Asked
            .At("module shop\nentity A { id: Int @primary; m: Int @| }")
            .Items.Single(x => x.Label == "check");

        await Assert.That(check.Snippet).IsEqualTo("check($0)");
    }

    // A query takes a list of any value type, which 'in' reads; a function takes a collection of values only.
    [Test]
    [Arguments("query q(v: |) { from i in Item select i }", true)]
    [Arguments("function f(v: |): Int = postgres::;f($v);", false)]
    public async Task A_parameter_takes_the_alias_of_a_list_as_its_place_does(
        string declaration,
        bool isOfQuery
    )
    {
        var types = Asked.Labels(
            "module shop\nalias Doubles = List<Double>\nalias Items = List<Item>\n" + declaration,
            Stock
        );

        await Assert.That(types.Contains("Doubles")).IsEqualTo(isOfQuery);
        await Assert.That(types).DoesNotContain("Items");
    }

    // What the collection cannot hold is refused; a number that widens to what it holds is not.
    [Test]
    [Arguments("b.hours.Contains(|)", "hour, b", "moment, small, text, std::now, stamp, who")]
    [Arguments("b.totals.Contains(|)", "small, b", "moment, hour, text, std::now, stamp, who")]
    [Arguments("b.scores.ContainsKey(|)", "text, who, b", "moment, hour, small, std::now, stamp")]
    [Arguments("b.scores.Contains(|)", "small, b", "moment, hour, text, std::now, stamp, who")]
    [Arguments("b.id == |", "small, moment, hour, text, std::now, stamp, who, b", "")]
    public async Task A_value_that_a_collection_cannot_hold_is_not_looked_for(
        string condition,
        string offered,
        string refused
    )
    {
        var labels = Asked
            .Labels(
                "module shop\nsession who: String\nfunction stamp(): DateTime = postgres::\"now\"\n"
                    + "entity Box { id: Int @primary; hours: Set<Time>; totals: List<Long>; scores: Map<String, Int> }\n"
                    + "query q(moment: DateTime, hour: Time, small: Int, text: String) "
                    + $"{{ from b in Box where {condition} select b }}"
            )
            .Select(x => x.Replace("session::", string.Empty))
            .ToList();

        await Assert.That(Among(offered)).IsEquivalentTo(Listed(offered));
        await Assert.That(Among(refused)).IsEmpty();

        IEnumerable<string> Among(string names) => Listed(names).Where(labels.Contains);
    }

    private static string[] Listed(string names) =>
        names.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private static IReadOnlyList<string> Declared(string declaration) =>
        Asked.Labels(
            """
            module shop
            scalar Plain extending String
            scalar Code extending String @max_length(3)
            scalar Raw extending Json
            alias PlainAlias = Plain
            alias CodeAlias = Code

            """ + declaration,
            Stock
        );

    private static IReadOnlyList<string> Labels(string unit) =>
        Asked.Labels("module shop\n" + unit, Stock);
}
