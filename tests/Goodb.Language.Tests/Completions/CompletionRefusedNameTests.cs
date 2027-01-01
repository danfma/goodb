using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Completions;

/// <summary>
/// Names that were offered where the build refuses them (#314). Each place says what is no longer offered there and what
/// still is, and the build is asked about both.
/// </summary>
public sealed class CompletionRefusedNameTests
{
    private const string Schema = """
        module shop

        entity Shop {
            id: Int @primary
            name: String
        }

        entity Sale {
            id: Int @primary
            shop: Shop
            other: Shop
            code: String
            note: String?
            amount: Decimal
            sold_at: DateTime
            day: Date
            tags: Set<String>
            hours: Map<DateTime, String>
            words: Map<String, String>
        }

        function new_id(): Uuid = postgres::"public.new_id", sqlite::"new_id"

        function twice(value: Decimal): Decimal = postgres::"public.twice", sqlite::"twice"

        """;

    private const string Net = """

        function net(total: Decimal, discount: Decimal?) { total - (discount ?? 0) }

        function one() { 1 }

        """;

    private const string Other = """
        module other

        function half(total: Decimal) { total / 2 }

        function two() { 2 }

        """;

    private const string Grouped =
        "query q(least: Decimal) { from s in Sale group s by s.code, s.day into g ";

    private const string Named =
        "query q() { let a = (from s in Sale select { s.id }); let b = (from s in Sale select { s.id }) ";

    [Test]
    // A group is no value: its keys are.
    [Arguments(
        Grouped + "where sum(from x in g select x.amount) >= | select { g.code } }",
        "g",
        "ORM617"
    )]
    [Arguments(Grouped + "order by | select { g.code } }", "g", "ORM617")]
    [Arguments(Grouped + "select { g.code; best = | } }", "g", "ORM617")]
    [Arguments(Grouped + "select { | } }", "g", "ORM617")]
    // What gives every row the same value orders and picks nothing.
    [Arguments("query q(least: Int) { from s in Sale order by | select s }", "least", "ORM065")]
    [Arguments(
        "query q(least: Int) { from s in Sale order by |, s.id select s }",
        "new_id",
        "ORM065"
    )]
    [Arguments(
        "query q() { from s in Sale order by s.id, | descending select s }",
        "now",
        "ORM065"
    )]
    [Arguments(
        "query q() { from s in Sale order by s.id pick 1 per | select s }",
        "new_id",
        "ORM679"
    )]
    [Arguments(
        "query q(n: Int) { from s in Sale order by s.id pick 1 per s.code, | select s }",
        "n",
        "ORM679"
    )]
    // A name that the list has.
    [Arguments(
        "query q() { from s in Sale group s by s.id, s.| into g select { g.id } }",
        "id",
        "ORM615"
    )]
    [Arguments(
        "query q() { from s in Sale group s by s.|, s.id into g select { g.id } }",
        "id",
        "ORM615"
    )]
    [Arguments(
        "query q() { from r in (from s in Sale select { s.id; k = 1; s.| }) select { r.k } }",
        "id",
        "ORM687"
    )]
    [Arguments(
        "query q() { from r in (from s in Sale select { s.|; k = 1; s.id }) select { r.k } }",
        "id",
        "ORM687"
    )]
    [Arguments(
        "query q() { from s in Sale group s by s.day.year, s.day.| into g select { g.year } }",
        "year",
        "ORM615"
    )]
    [Arguments(
        "query q() { from s in Sale group s by s.id into g select { g.id; | } }",
        "g.id",
        "ORM028"
    )]
    [Arguments(
        "query q() { from s in Sale group s by s.id into g select { g.id; g.| } }",
        "id",
        "ORM028"
    )]
    // A view is given its type.
    [Arguments("view V { from s in Sale select { s.id; total = s.amount } | }", "into", "ORM688")]
    // 'also' joins queries, and 'join' takes an entity.
    [Arguments(Named + "from r in | also b select { r.id } }", "Sale", "ORM140")]
    [Arguments(Named + "from r in a join s in | on s.id == r.id select { r.id } }", "b", "ORM140")]
    // The result of a query is its row.
    [Arguments("query q() { from s in Sale let t = s.amount select | }", "t", "ORM022")]
    [Arguments(
        "query q() { from s in Sale join h in Shop on h.id == s.shop.id select | }",
        "h",
        "ORM022"
    )]
    // What is looked for is of the type of what is looked in.
    [Arguments(
        "query q(n: Int) { from s in Sale where contains(s.code, |) select s }",
        "n",
        "ORM065"
    )]
    [Arguments(
        "query q() { from s in Sale where starts_with(s.code, |) select s }",
        "new_id",
        "ORM065"
    )]
    [Arguments("query q() { from s in Sale where ends_with(s.code, |) select s }", "now", "ORM065")]
    [Arguments("query q() { from s in Sale where trim(|) == \"a\" select s }", "new_id", "ORM065")]
    [Arguments("query q(n: Int) { from s in Sale where | in s.tags select s }", "n", "ORM065")]
    [Arguments("query q() { from s in Sale where | not in s.tags select s }", "new_id", "ORM065")]
    [Arguments("query q() { from s in Sale where has_key(s.hours, |) select s }", "now", "ORM065")]
    [Arguments(
        "query q(k: String?) { from s in Sale select { s.id; w = s.words[|] } }",
        "k",
        "ORM065"
    )]
    // Only what may be missing is tested for it.
    [Arguments("query q(n: Int) { from s in Sale where | is null select s }", "n", "ORM065")]
    [Arguments("query q() { from s in Sale where | is not null select s }", "now", "ORM065")]
    public async Task What_the_build_refuses_is_not_offered(string unit, string name, string code)
    {
        var item = Written(name);

        await Assert.That(Asked.Labels(Schema + unit)).DoesNotContain(name);
        await Assert.That(Errors(WithName(unit, item)).Select(CodeOf)).Contains(code);
    }

    [Test]
    [Arguments(Grouped + "where max(from x in g select x.code) >= | select { g.code } }", "g.code")]
    [Arguments(Grouped + "order by | select { g.code } }", "g.day")]
    [Arguments(Grouped + "select { g.code; best = | } }", "g.day")]
    [Arguments(Grouped + "select { | } }", "g.code")]
    [Arguments(Grouped + "select { n = count(|) } }", "g")]
    [Arguments(Grouped + "select { |.code } }", "g")]
    [Arguments("query q() { from s in Sale let t = s.amount order by | select s }", "t")]
    [Arguments(
        "query q(least: Decimal) { from s in Sale order by | - s.amount select s }",
        "least"
    )]
    [Arguments(
        "query q() { from s in Sale let t = s.day order by s.id pick 1 per | select s }",
        "t"
    )]
    // The part of a date has a name of its own, and so has a member of the reference.
    [Arguments(
        "query q() { from s in Sale group s by s.day, s.|.year into g select { g.day } }",
        "day"
    )]
    [Arguments(
        "query q() { from s in Sale group s by s.id, id2 = s.| into g select { g.id } }",
        "id"
    )]
    [Arguments("query q() { from s in Sale group s by s.id, s.| into g select { g.id } }", "code")]
    [Arguments(
        "query q() { from r in (from s in Sale select { s.id; k = s.| }) select { r.k } }",
        "id"
    )]
    [Arguments("query q() { from s in Sale select { s.id; total = s.amount } | }", "into X")]
    [Arguments(Named + "from r in | also b select { r.id } }", "a")]
    [Arguments(Named + "from r in | select { r.id } }", "a")]
    [Arguments(Named + "from r in a join s in | on s.id == r.id select { r.id } }", "Sale")]
    [Arguments("query q() { from s in Sale let t = s.amount select | }", "s")]
    [Arguments("query q() { from s in Sale select { n = (from x in Sale select |) } }", "x.id")]
    [Arguments(
        "query q(part: String) { from s in Sale where contains(s.code, |) select s }",
        "part"
    )]
    [Arguments("query q(tag: String) { from s in Sale where | in s.tags select s }", "tag")]
    [Arguments("query q(at: DateTime) { from s in Sale where has_key(s.hours, |) select s }", "at")]
    [Arguments("query q(k: String) { from s in Sale select { s.id; w = s.words[|] } }", "k")]
    [Arguments(
        "query q(k: String? = null) { from s in Sale where s.words[|] == \"a\" when k select s }",
        "k"
    )]
    [Arguments("query q(n: Int?) { from s in Sale where | is null || s.id > 1 select s }", "n")]
    [Arguments(
        "mutation m() { with gone = (delete Sale s where s.id == 1 returning one s.note); update Sale u where | is null || u.id == 2 set { u.code = \"a\" } }",
        "gone"
    )]
    [Arguments("query q() { from s in Sale select { s.id; w = s.hours[|] } }", "s.sold_at")]
    [Arguments("query q() { from s in Sale where s.hours[|] == \"a\" select s }", "s.sold_at")]
    // A line that goes on gives no name.
    [Arguments(
        "query q() { from r in (from s in Sale select { total = s.amount *\n s.id; s.| }) select { r.total } }",
        "id"
    )]
    public async Task What_the_build_takes_is_still_offered(string unit, string name)
    {
        var item = Written(name);
        // A path is typed after the name that begins it.
        var label = name switch
        {
            "x.id" => "x",
            "s.sold_at" => "s",
            "into X" => "into",
            _ => name,
        };

        await Assert.That(Asked.Labels(Schema + unit)).Contains(label);
        await Assert.That(Errors(WithName(unit, item))).IsEmpty();
    }

    // What is true or false is no text, and begins one before '?'.
    [Test]
    [Arguments("ends_with(s.code, |)", "ends_with", "ends_with(s.code, \"b\")")]
    [Arguments("ends_with(s.code, |)", "flag", "flag")]
    [Arguments("trim(|) == \"a\"", "contains", "contains(s.code, \"b\")")]
    [Arguments("length(|) > 1", "has_key", "has_key(s.words, \"b\")")]
    public async Task What_a_choice_starts_with_is_offered_where_a_text_is_taken(
        string condition,
        string name,
        string written
    )
    {
        var unit = Schema + $"query q(flag: Bool) {{ from s in Sale where {condition} select s }}";

        await Assert.That(Asked.Labels(unit)).Contains(name);
        await Assert.That(ErrorsOf(WithName(unit, $"{written} ? \"c\" : \"z\""))).IsEmpty();
    }

    // A function with a body may differ from row to row as one of the database does, where it takes a member (103).
    [Test]
    [Arguments("from s in Sale order by | select s", "net", "net(s.amount, s.amount)")]
    [Arguments("from s in Sale order by s.id, | descending select s", "other.half", null)]
    [Arguments(
        "from s in Sale order by s.id pick 1 per | select s",
        "net",
        "net(s.amount, s.amount)"
    )]
    [Arguments("from s in Sale order by s.id pick 1 per s.code, | select s", "other.half", null)]
    public async Task A_function_with_a_body_orders_and_picks_rows(
        string body,
        string name,
        string? call
    )
    {
        var unit = "query q() { " + body + " }";
        var labels = Asked.Labels(Schema + Net + unit, Other);
        var written = WithName(Schema + Net + unit, call ?? "other.half(s.amount)");

        await Assert.That(labels).Contains(name);
        await Assert.That(labels).DoesNotContain("one");
        await Assert.That(labels).DoesNotContain("other.two");
        await Assert.That(ErrorsOf(written, Other)).IsEmpty();
    }

    // One without parameters gives every row the same value.
    [Test]
    [Arguments("from s in Sale order by | select s", "one", "ORM065")]
    [Arguments("from s in Sale order by | select s", "other.two", "ORM065")]
    [Arguments("from s in Sale order by s.id pick 1 per | select s", "one", "ORM679")]
    [Arguments("from s in Sale order by s.id pick 1 per | select s", "other.two", "ORM679")]
    public async Task A_function_with_a_body_and_no_parameter_orders_and_picks_nothing(
        string body,
        string name,
        string code
    )
    {
        var unit = Schema + Net + "query q() { " + body + " }";

        await Assert.That(Asked.Labels(unit, Other)).DoesNotContain(name);
        await Assert
            .That(ErrorsOf(WithName(unit, name + "()"), Other).Select(CodeOf))
            .Contains(code);
    }

    // An index is computed by the database, which has no function with a body.
    [Test]
    public async Task An_index_is_offered_no_function_with_a_body()
    {
        var text = Entity("index(code, |)") + Net;
        var labels = Asked.Labels(text, Other);

        await Assert.That(labels).Contains("amount");
        await Assert.That(labels).DoesNotContain("net");
        await Assert.That(labels).DoesNotContain("other.half");
        await Assert
            .That(ErrorsOf(WithName(text, "net(amount, amount)"), Other).Select(CodeOf))
            .Contains("ORM508");
    }

    [Test]
    [Arguments("index(code, |)", "code", "ORM508")]
    [Arguments("index(|, code)", "code", "ORM508")]
    [Arguments("unique(code, |, where: id > 1)", "code", "ORM508")]
    [Arguments("postgres::index(code, |, include: (id))", "id", "ORM510")]
    [Arguments("postgres::index(code, include: (|))", "code", "ORM510")]
    [Arguments("postgres::index(code, include: (id, |))", "id", "ORM508")]
    public async Task A_member_that_an_index_has_is_not_offered_again(
        string rule,
        string member,
        string code
    )
    {
        var labels = Asked.Labels(Entity(rule));

        await Assert.That(labels).DoesNotContain(member);
        await Assert.That(labels).Contains("amount");
        await Assert.That(ErrorsOf(Filled(rule, member)).Select(CodeOf)).Contains(code);
        await Assert.That(ErrorsOf(Filled(rule, "amount"))).IsEmpty();
    }

    // The name alone means what the module declares, whatever entity another one calls the same.
    [Test]
    public async Task An_entity_of_another_module_is_not_offered_where_its_name_means_something_else()
    {
        const string Other =
            "module other\n\nentity Wide { id: Int @primary }\n\nentity Free { id: Int @primary }\n";
        const string Before =
            "module shop\n\nscalar Wide extending String\n\nentity Box {\n    id: Int @primary\n    held: ";

        var labels = Asked.At(Before + "|\n}\n", Other).Items;

        await Assert
            .That(labels.Where(x => x.Label == "Wide").Select(x => x.Kind))
            .IsEquivalentTo([CompletionKind.Scalar]);

        await Assert.That(labels.Select(x => x.Label)).Contains("Free");
    }

    // Before its reference, a part leaves it the columns that it does not bring.
    [Test]
    [Arguments("index(child, |)", false)]
    [Arguments("index(|, child)", true)]
    public async Task A_part_is_offered_where_its_reference_does_not_bring_it(
        string rule,
        bool isTaken
    )
    {
        var text = """
            module shop

            entity Child {
                tenant_id: Int
                id: Int

                rules {
                    primary(tenant_id, id)
                }
            }

            entity Stay {
                id: Int @primary
                tenant_id: Int
                child: Child by (tenant_id shared, id)

                rules {
                    RULE
                }
            }
            """.Replace("RULE", rule, StringComparison.Ordinal);

        await Assert.That(Asked.Labels(text).Contains("child.id")).IsEqualTo(isTaken);
        await Assert.That(ErrorsOf(WithName(text, "child.id")).Count == 0).IsEqualTo(isTaken);
    }

    // The elements of a Set are told apart by its own key, which the shape has to select.
    [Test]
    [Arguments("labels", "labels: { code }", "labels: { ${0:code} }")]
    [Arguments("slots", "slots: { shelf: { id }; number }", "slots: { shelf: { id }; number$0 }")]
    [Arguments("marks", "marks: { id }", "marks: { ${0:id} }")]
    public async Task A_collection_is_written_with_what_its_shape_has_to_select(
        string name,
        string written,
        string snippet
    )
    {
        const string Shelves = """
            module shop

            entity Shelf {
                id: Int @primary
                labels: Set<Label>(key: code)
                marks: Bag<Label>
                slots: Set<Slot>
            }

            entity Label {
                id: Int @primary
                shelf: Shelf
                code: String

                rules {
                    unique(shelf, code)
                }
            }

            entity Slot {
                shelf: Shelf
                number: Int

                rules {
                    primary(shelf, number)
                }
            }

            query q() { from s in Shelf select s { | } }
            """;

        var item = Asked.At(Shelves).Items.Single(x => x.Label == name);

        await Assert.That(item.Written).IsEqualTo(written);
        await Assert.That(item.Snippet).IsEqualTo(snippet);
        await Assert.That(ErrorsOf(WithName(Shelves, written))).IsEmpty();
    }

    // A reference is of a key by the rule 'primary(…)', and takes no '@primary'.
    [Test]
    [Arguments(" @primary", false)]
    [Arguments("", true)]
    public async Task An_entity_is_offered_where_no_primary_follows(string mark, bool isTaken)
    {
        var text =
            $"module shop\n\nentity Shelf {{\n    id: Int @primary\n}}\n\nentity Book {{\n    shelf: |{mark}\n    number: Int\n"
            + (isTaken ? "\n    rules {\n        primary(shelf, number)\n    }\n}\n" : "}\n");

        var labels = Asked.Labels(text);
        var errors = ErrorsOf(WithName(text, "Shelf"));

        await Assert.That(labels.Contains("Shelf")).IsEqualTo(isTaken);
        await Assert.That(labels).Contains("Int");
        await Assert.That(errors.Count == 0).IsEqualTo(isTaken);
    }

    private static string Entity(string rule) =>
        "module shop\n\nentity Lot {\n    id: Int @primary\n    code: String\n    amount: Decimal\n\n    rules {\n        "
        + rule
        + "\n    }\n}\n";

    private static string Filled(string rule, string member) => Entity(WithName(rule, member));

    private static string Written(string name) =>
        name switch
        {
            "new_id" => "new_id()",
            "now" => "now()",
            "into" => "into App.Built",
            "into X" => "into App.Built",
            _ => name,
        };

    // At the first '|', as '||' may come after it.
    private static string WithName(string text, string name) =>
        text.Remove(text.IndexOf('|'), 1).Insert(text.IndexOf('|'), name);

    private static List<string> Errors(string unit) => ErrorsOf(Schema + unit);

    private static string CodeOf(string error) => error.Split(' ')[0];

    private static List<string> ErrorsOf(string text, params string[] others) =>
        [
            .. ProjectCheck
                .Run(
                    [
                        new ProjectFile("/sample/a.goql", text),
                        .. others.Select((x, i) => new ProjectFile($"/sample/b{i}.goql", x)),
                    ],
                    RepositoryProjects.Settings
                )
                .Diagnostics.Where(x => x.IsError)
                .Select(x => $"{x.Descriptor.Id} {x.Message}"),
        ];
}
