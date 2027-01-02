using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039, fifth slice: each place of the table of the specification, with nothing written and in the middle of a
// word, beside a valid rest and beside an error elsewhere.
public sealed class CompletionPlaceTests
{
    // What only the file that declares them may use, ahead of what is asked about.
    private const string Local = """
        scalar Code extending String @max_length(3)
        trait Named { name: String }
        abstract entity Stamped { stamp: DateTime @default(now()) }
        entity Local { id: Uuid @primary }

        """;

    private const string Store = """
        module shop

        entity Customer {
            id: Uuid @primary
            name: String
        }

        entity Line {
            id: Uuid @primary
            quantity: Int
            order: Order
        }

        entity Order {
            id: Int @primary @generated
            buyer: Customer
            note: String?
            total: Int
            lines: Set<Line>(owner: order)
        }

        entity Seat {
            row: Int
            column: Int

            rules {
              primary(row, column)
            }
        }

        function folded(value: String): String = "lower"

        """;

    // An error before the place, which gives up its own declaration and nothing else.
    private const string Broken = "query broken() { from z in Customer where select z }\n";

    // ~ stands where the word is written: nothing of it, or its first letters.
    public static IEnumerable<(string Text, string Word, string Offered, string Left)> Places()
    {
        yield return ("~", "entity", "entity,query,mutation,scalar,trait,alias", "from");
        yield return ("entity A { id: Uuid @primary }\n~", "scalar", "scalar,entity", "where");
        yield return ("entity A { m: ~; }", "String", "String,Code,Local,Set,Customer", "Named");
        yield return ("entity A { m: Set<~> }", "Local", "Local,String,Customer", "Set");
        yield return ("entity A { m: Map<String, ~> }", "Local", "Local,Int,Customer", "Set");
        yield return (
            "query q(p: ~) { from c in Customer select c }",
            "Uuid",
            "Uuid,Seat,Code,Customer",
            "Named"
        );
        yield return ("function f(v: ~): String = \"x\"", "String", "String", "Customer");
        yield return ("function f(v: String): ~ = \"x\";", "Bool", "Bool", "Customer");
        yield return ("entity A extending ~ { }", "Named", "Named,Stamped", "Customer,String");
        yield return ("scalar S extending ~;", "String", "String,Int", "Named,Customer");
        yield return (
            "entity A { m: String @~ }",
            "unique",
            "unique,max_length",
            "table,max,concurrency"
        );
        yield return ("entity A { m: Int @~ }", "max", "max,concurrency", "max_length,regex");
        yield return ("@~\nentity A { id: Uuid @primary }", "table", "table", "max_length");
        yield return ("entity A { m: String @unique @~ }", "max_length", "max_length", "unique");
        yield return (
            "query q() { from c in ~ select c }",
            "Order",
            "Order,Line,Customer",
            "Named,String"
        );
        yield return (
            "query q() { from o in Order join l in ~ on l.order == o select o }",
            "Line",
            "Line",
            "String"
        );
        // Feature 120: a 'join' follows a reference or a collection of a row before it, and no value.
        yield return (
            "query q() { from o in Order join l in ~ select o }",
            "Line",
            "Line,o.lines,o.buyer",
            "o.total,String"
        );
        yield return (
            "query q() { from o in Order join l in o.~ select o }",
            "lines",
            "lines,buyer",
            "total,id"
        );
        yield return (
            "query q() { from o in Order left join c in o.lines join x in c.~ select o }",
            "order",
            "order",
            "quantity,id"
        );
        yield return (
            "query q() { from o in Order join c in o.buyer where c.~ select o }",
            "name",
            "name",
            "total"
        );
        yield return (
            "query q() { from o in Order join l in o.lines where l.~ select o }",
            "order",
            "order",
            "total"
        );
        yield return (
            "query q() { from o in Order join l in o.lines ~ }",
            "on",
            "on,where,select",
            "in"
        );
        yield return ("query q() { from o in Order join l in Line ~ }", "on", "on", "where");
        // Feature 070: the commands of a mutation and the block 'atomic'.
        yield return (
            "mutation m() { ~ }",
            "atomic",
            "atomic,with,insert,update,delete",
            "from,mode"
        );
        yield return (
            "mutation m() { insert Order o { o.total = 1 }\n ~ }",
            "atomic",
            "atomic,with,insert",
            "from,mode"
        );
        yield return (
            "mutation m() { atomic { ~ } }",
            "insert",
            "insert,update,delete,with",
            "from"
        );
        yield return ("mutation m() { atomic(~) { delete Order o } }", "mode", "mode", "insert");
        yield return ("mutation m() { insert ~ x { } }", "Order", "Order", "Named");
        yield return ("mutation m() { update ~ x set { } }", "Order", "Order", "Named");
        yield return ("mutation m() { delete ~ x }", "Order", "Order", "Named");
        yield return (
            "query q() { from o in Order where o.~ select o }",
            "total",
            "total,buyer",
            "name"
        );
        yield return (
            "query q() { from o in Order where o.buyer.~ select o }",
            "name",
            "name,id",
            "total"
        );
        yield return (
            "query q() { from o in Order let r = o.buyer; where r?.~ select o }",
            "name",
            "name",
            "total"
        );
        yield return (
            "query q() { from o in Order where length(~) > 1 select o }",
            "trim",
            "trim,lower,upper,o,contains",
            "length,now"
        );
        yield return (
            "query q(tz: String, at: DateTime, wall: LocalDateTime, day: Date, hour: Time) { select { x = datetime(~, hour, tz) } }",
            "day",
            "day,at,wall",
            "tz,hour,length"
        );
        yield return (
            "query q(tz: String, at: DateTime, day: Date, hour: Time) { select { x = std.datetime(day, hour, ~) } }",
            "tz",
            "tz,lower",
            "at,day,hour,now"
        );
        yield return (
            "query q() { from o in Order where ~ select o }",
            "count",
            "count,any,all,sum,average,min,max",
            "Count"
        );
        yield return (
            "query q(wanted: Int) { from o in Order let t = o.total; where ~ select o }",
            "wanted",
            "wanted,o,t,folded",
            "l"
        );
        yield return (
            "mutation m() { with made = (insert Customer c { c.name = \"a\" })\n insert Order o { o.buyer = ~ } }",
            "made",
            "made",
            "c"
        );
        yield return (
            "query q() { from o in Order ~ select o }",
            "where",
            "where,order by,join,let",
            "set"
        );
        yield return (
            "query q() { from o in Order order by o.total ~ select o }",
            "skip",
            "skip,take",
            "set"
        );
        yield return (
            "query q() { from o in Order select o { total; ~ } }",
            "note",
            "note,buyer",
            "total"
        );
        yield return (
            "mutation m() { update Order o where o.id == 1 set { o.total = 1 } returning one { o.id; o.~ } }",
            "note",
            "note,buyer",
            "id,lines"
        );
        yield return (
            "mutation m() { update Order o where o.id == 1 set { o.total = 1 } returning one { o.id; o.buyer.~ } }",
            "id",
            "id",
            "name,total"
        );
        yield return (
            "mutation m() { delete Order o where o.id == 1 returning one o.buyer.~ }",
            "id",
            "id",
            "name,total"
        );
        yield return (
            "mutation m() { update Order o where o.id == 1 set { o.total = 1 } returning one o.~ }",
            "buyer",
            "buyer,total",
            "note,lines"
        );
        yield return (
            "mutation m() { insert Order o { o.total = 1; o.~ } }",
            "buyer",
            "buyer,note",
            "total,id"
        );
        yield return (
            "mutation m() { update Order o where o.id == 1 set { o.total = 1; o.~ } }",
            "note",
            "note,buyer",
            "total"
        );
    }

    [Test]
    [MethodDataSource(nameof(Places))]
    public async Task What_may_stand_there_is_offered(
        string text,
        string word,
        string offered,
        string left
    )
    {
        // The half of the word, which is written over what would be there.
        var half = word[..((word.Length + 1) / 2)];

        foreach (var written in new[] { "|", half + "|" })
        {
            foreach (var before in new[] { string.Empty, Broken })
            {
                var labels = Asked.Labels(Placed(text, before, written), Store);

                await Assert.That(labels).Contains(word);

                foreach (var one in offered.Split(','))
                {
                    await Assert.That(labels).Contains(one);
                }

                foreach (var one in left.Split(','))
                {
                    await Assert.That(labels).DoesNotContain(one);
                }
            }
        }
    }

    // #418: the row of a write holds of a reference the key that it refers by, and nothing beyond it.
    [Test]
    [Arguments("spot.|", "hall,row")]
    [Arguments("spot.hall.|", "id")]
    [Arguments("named.|", "code")]
    [Arguments("named.code.|", "")]
    [Arguments("spot.label.|", "")]
    [Arguments("spot.hall.place.|", "")]
    public async Task A_returning_goes_through_a_reference_to_the_parts_of_its_key(
        string path,
        string offered
    )
    {
        const string halls = """
            module shop

            entity Town { id: Int @primary }
            entity Hall { id: Int @primary; code: String @unique; place: Town }
            entity Spot { hall: Hall; row: Int; label: String; rules { primary(hall, row) } }
            entity Visit { id: Int @primary; spot: Spot?; named: Hall by (code) }
            """;

        var labels = Asked.Labels(
            $"module shop\nmutation m() {{ delete Visit v where v.id == 1 returning {{ v.{path} }} }}",
            halls
        );

        await Assert.That(string.Join(",", labels.Order())).IsEqualTo(offered);
    }

    // Feature 070: a mode is written with its quotes.
    [Test]
    public async Task The_modes_of_a_block_are_offered_as_texts()
    {
        var asked = Asked.At(
            "module shop\nmutation m() { atomic(mode: |) { delete Order o } }",
            Store
        );

        await Assert
            .That(string.Join(",", asked.Items.Select(x => x.Label + "=" + x.Text).Order()))
            .IsEqualTo("checkpoint=\"checkpoint\",transaction=\"transaction\"");
    }

    // A reference is taken with what of it is taken.
    [Test]
    public async Task A_reference_in_a_shape_comes_with_its_key_unless_that_is_written()
    {
        var bare = Asked.At("module shop\nquery q() { from o in Order select o { | } }", Store);
        var opened = Asked.At(
            "module shop\nquery q() { from o in Order select o { buy|: { name } } }",
            Store
        );

        await Assert
            .That(bare.Items.Single(x => x.Label == "buyer").Text)
            .IsEqualTo("buyer: { id }");
        await Assert.That(opened.Items.Single(x => x.Label == "buyer").Text).IsEqualTo("buyer");
    }

    // After 'from', the result is a row, a value that 'let' names, or a projection.
    [Test]
    public async Task A_function_is_offered_where_the_result_of_a_query_is_named()
    {
        var labels = Asked.Labels("module shop\nquery q() { from o in Order select | }", Store);

        await Assert.That(labels).Contains("o").And.Contains("folded");
    }

    [Test]
    public async Task Only_what_refers_leads_to_a_collection_that_is_read()
    {
        var labels = Asked.Labels(
            "module shop\nquery q() { from o in Order select { lines = (from l in o.| select l) } }",
            Store
        );

        await Assert.That(labels).Contains("lines").And.DoesNotContain("buyer");
        await Assert.That(labels).DoesNotContain("total").And.DoesNotContain("note");
    }

    // A reference is a step of the path, and is offered where some path from it ends in a collection.
    [Test]
    [Arguments("(from x in c.| select x.id)", "chapter")]
    [Arguments("count(from x in c.| select x)", "chapter")]
    [Arguments("(from x in c.chapter.| select x.id)", "book,notes")]
    [Arguments("(from x in c.chapter.book.| select x.id)", "chapters")]
    public async Task Only_a_reference_on_the_way_to_a_collection_starts_a_source(
        string query,
        string expected
    )
    {
        const string books = """
            module books
            entity Author { id: Int @primary; name: String; mentor: Author?; country: Country }
            entity Country { id: Int @primary; president: Author? }
            entity Book { id: Int @primary; author: Author; chapters: Set<Chapter> }
            entity Chapter { id: Int @primary; book: Book; notes: Bag<Note> }
            entity Note { id: Int @primary; chapter: Chapter; author: Author; reviewer: Author? }

            """;

        var labels = Asked.Labels(
            $"{books}query q() {{ from c in Note select {{ c.id; found = {query} }} }}"
        );

        await Assert.That(string.Join(",", labels.Order())).IsEqualTo(expected);
    }

    [Test]
    [Arguments("query q(wanted: Int) { from o in Order select { o.id; | } }")]
    [Arguments(
        "mutation m(wanted: Int) { delete Order o where o.total == wanted returning one { o.id; | } }"
    )]
    public async Task Where_only_a_name_is_taken_no_value_that_needs_one_is_offered(string text)
    {
        var labels = Asked.Labels("module shop\n" + text, Store);

        await Assert.That(labels).DoesNotContain("folded").And.DoesNotContain("wanted");
    }

    // The row of a 'join' is no value alone, and starts the path of one (127).
    [Test]
    public async Task A_select_goes_through_a_joined_row_to_a_value_alone()
    {
        const string query =
            "module shop\nquery q() { from v in Visit join o in Order on o.id == v.id select ";

        await Assert.That(Asked.Labels(query + "| }", Store)).Contains("o");
        await Assert.That(Asked.Labels(query + "o.| }", Store)).Contains("total");
    }

    // What is made of the written row (127): no aggregate, no query, no collection and no name of a 'with'.
    [Test]
    [Arguments("returning one |", "o,folded,wanted", "count,held")]
    [Arguments("returning one { n = | }", "o,folded,wanted", "count,held")]
    [Arguments("returning one { n = (| }", "o,folded,wanted", "from,count,held")]
    [Arguments("returning one { n = o.| }", "id,note,total,buyer", "lines")]
    [Arguments("returning one { n = folded(o.|) }", "note,id", "lines")]
    [Arguments("returning one folded(o.|)", "note,id", "lines")]
    public async Task A_returning_takes_a_value_of_the_row(
        string returning,
        string offered,
        string left
    )
    {
        var labels = Asked.Labels(
            "module shop\nmutation m(wanted: Int) { atomic {\n"
                + "with held = (delete Order o where o.id == 1 returning one o.total)\n"
                + $"delete Order o where o.total == wanted {returning}\n}} }}",
            Store
        );

        foreach (var one in offered.Split(','))
        {
            await Assert.That(labels).Contains(one);
        }

        foreach (var one in left.Split(','))
        {
            await Assert.That(labels).DoesNotContain(one);
        }
    }

    // One without a key cannot be reached (ORM098), unless the reference says by what.
    [Test]
    [Arguments("Shelf", "")]
    [Arguments("Shelf by (code)", "shelf")]
    public async Task A_reference_to_an_entity_without_a_key_starts_no_source(
        string type,
        string expected
    )
    {
        var books = $$"""
            module books
            entity Shelf { code: Int @unique; books: Set<Book> }
            entity Book { id: Int @primary; shelf: {{type}} }

            """;

        var labels = Asked.Labels(
            $"{books}query q() {{ from b in Book select {{ b.id; n = count(from x in b.| select x) }} }}"
        );

        await Assert.That(string.Join(",", labels.Order())).IsEqualTo(expected);
    }

    [Test]
    [Arguments("// from u in |")]
    [Arguments("/// entity |")]
    [Arguments("query q() { from c in Customer where c.name == \"a|\" select c }")]
    [Arguments("query q() { from c in Customer where c.name == \"a.|")]
    public async Task In_a_comment_or_a_string_nothing_is_offered(string text) =>
        await Assert.That(Asked.Labels("module shop\n" + text, Store)).IsEmpty();

    [Test]
    [Arguments("mutation m() { insert Order o { o.total = 1; | } }")]
    [Arguments("mutation m() { update Order o where o.id == 1 set { o.total = 1; | } }")]
    public async Task With_nothing_written_a_member_is_offered_with_its_row(string text)
    {
        var labels = Asked.Labels("module shop\n" + text, Store);

        await Assert.That(labels).Contains("o.note").And.Contains("o.buyer");
        await Assert.That(labels).DoesNotContain("o.total").And.DoesNotContain("o.id");
    }

    [Test]
    public async Task The_required_members_come_first_and_the_generated_never()
    {
        var labels = Asked.Labels("module shop\nmutation m() { insert Order o { | } }", Store);

        await Assert.That(labels[^1]).IsEqualTo("o.note");
        await Assert.That(labels).DoesNotContain("o.id");
    }

    // A declaration comes before the units, where the place is one of them.
    private static string Placed(string text, string before, string written)
    {
        var placed = text.Replace("~", written, StringComparison.Ordinal);

        return "module shop\n" + Local + before + placed;
    }
}
