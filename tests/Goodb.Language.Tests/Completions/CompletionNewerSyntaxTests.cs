using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039: completion over missing values (052), row locks (059), SQL checks (061), the column types of functions
// (062), and scalars as parameter types (045).
public sealed class CompletionNewerSyntaxTests
{
    private const string Shop = """
        module shop

        scalar Sku extending String @max_length(8)

        entity Writer {
            id: Int @primary
            name: String
            books: Set<Book>
        }

        entity Chapter {
            id: Int @primary
            book: Book
        }

        entity Book {
            id: Int @primary
            sku: Sku
            title: String?
            writer: Writer
            tags: Set<String>
            chapters: Set<Chapter>
            pages: Map<String, Int>
        }

        """;

    private static readonly string[] Locks = ["lock"];

    private const string Times = """
        module app
        scalar Moment extending DateTime
        scalar WallTime extending LocalDateTime
        session seen: DateTime
        session opened: WallTime
        function stamped(): DateTime = "now"
        function walled(): LocalDateTime = "public.wall_time"
        entity Slot { at: LocalDateTime @primary }
        entity A {
            id: Int @primary; at: DateTime; local: LocalDateTime; named: Moment; done: Bool; later: LocalDateTime?; due: Slot
        }
        mutation m(instant: DateTime, wall: LocalDateTime, named_instant: Moment, named_wall: WallTime, text: String, maybe: DateTime?) {

        """;

    [Test]
    public async Task A_row_lock_is_offered_where_a_query_takes_one()
    {
        var afterSource = Query("from b in Book |");
        var afterPage = Query("from b in Book order by b.id take 1 | select b");
        var written = Query("from b in Book lock b to delete | select b");

        await Assert.That(afterSource.Intersect(Locks)).IsEquivalentTo(Locks);
        await Assert.That(afterPage.Intersect(Locks)).IsEquivalentTo(Locks);

        await Assert.That(written).IsEquivalentTo(["skip locked", "nowait", "lock", "select"]);
    }

    [Test]
    [Arguments("from b in Book skip 1 | select b")]
    [Arguments("from b in Book take 1 where b.id > 1 | select b")]
    [Arguments("from b in Book select b |")]
    [Arguments("from b in Book let w = (from x in Writer |); select b")]
    [Arguments("from b in Book take 1 let t = b.title | select b")]
    [Arguments("from b in Book | where b.id == 1 select b")]
    [Arguments("from b in Book | select distinct b")]
    [Arguments("from w in Writer where count(w.books) > 0 | select w")]
    [Arguments("from w in Writer order by any(w.books) | select w")]
    [Arguments("from w in Writer let t = any(w.books); where t | select w")]
    public async Task A_row_lock_is_not_offered_where_it_is_refused(string body)
    {
        await Assert.That(Query(body).Intersect(Locks)).IsEmpty();
    }

    [Test]
    [Arguments("lock |", "b")]
    [Arguments("lock b.|", "writer")]
    [Arguments("lock b |", "to")]
    [Arguments("lock b to |", "delete,update,read,keep")]
    [Arguments("lock b to update skip | select b", "locked")]
    [Arguments("lock b to update nowait | select b", "select,lock")]
    [Arguments("lock b to update lock |", "b")]
    [Arguments("lock b.writer to keep lock b.|", "")]
    public async Task What_is_left_of_a_row_lock_is_offered(string written, string expected)
    {
        await Assert
            .That(Query("from b in Book " + written))
            .IsEquivalentTo(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    [Test]
    [Arguments("from b in Book skip 1 lock |")]
    [Arguments("from b in Book skip 1 lock b to delete |")]
    [Arguments("from b in Book skip 1 lock b.|")]
    [Arguments("from b in Book let w = (from x in Writer lock |); select b")]
    [Arguments("from w in Writer where count(w.books) > 0 lock |")]
    public async Task Nothing_of_a_row_lock_is_offered_in_one_that_is_refused(string body)
    {
        await Assert.That(Query(body).Except(["select"])).IsEmpty();
    }

    [Test]
    [Arguments("from w in Writer where any(w.books) | select w")]
    [Arguments("from w in Writer where !all(from b in w.books select b.id > 1) | select w")]
    public async Task A_row_lock_is_offered_after_any_and_all_of_a_where(string body)
    {
        await Assert.That(Query(body)).Contains("lock");
    }

    [Test]
    public async Task A_row_lock_is_offered_after_what_counts_the_values_of_a_column()
    {
        var labels = Query("from b in Book where count(b.tags) > 1 | select b");

        await Assert.That(labels).Contains("lock");
    }

    [Test]
    [Arguments("from b in Book where any(from x in Book where count(x.tags) > 0) | select b")]
    [Arguments("from b in Book where all(from x in Book select count(x.pages) > 0) | select b")]
    [Arguments(
        "from b in Book let t = b.tags; where any(from x in Book where count(t) > 0) | select b"
    )]
    public async Task A_row_lock_is_offered_after_counting_a_column_inside_any_or_all(string body)
    {
        await Assert.That(Query(body)).Contains("lock");
    }

    [Test]
    public async Task A_row_lock_is_not_offered_after_counting_a_table_collection_inside_any()
    {
        var labels = Query(
            "from b in Book where any(from x in Book where count(x.chapters) > 0) | select b"
        );

        await Assert.That(labels).DoesNotContain("lock");
    }

    [Test]
    public async Task One_is_offered_where_a_query_or_a_write_may_say_it()
    {
        await Assert.That(Query("from b in Book select |")).Contains("one");

        await Assert
            .That(Query("from w in Writer select { last = (from b in w.books take 1 select |) }"))
            .Contains("one");

        await Assert
            .That(Mutation("update Book b where b.id == 1 set { b.title = \"a\" } returning |"))
            .Contains("one");

        await Assert.That(Mutation("delete Book b where b.id == 1 returning |")).Contains("one");
    }

    [Test]
    public async Task One_is_not_offered_where_there_is_no_choice()
    {
        await Assert.That(Query("from b in Book select distinct |")).DoesNotContain("one");
        await Assert.That(Query("from b in Book select one |")).DoesNotContain("one");
        await Assert
            .That(Query("from b in Book where count(from x in Book select |) > 1 select b"))
            .DoesNotContain("one");
        await Assert.That(Mutation("insert Book b { b.id = 1 } returning |")).DoesNotContain("one");
    }

    [Test]
    public async Task Distinct_is_not_offered_to_a_query_that_locks()
    {
        await Assert.That(Query("from b in Book select |")).Contains("distinct");
        await Assert
            .That(Query("from b in Book lock b to delete select |"))
            .DoesNotContain("distinct");
    }

    // What is offered of a lock, put in its place, is not refused.
    [Test]
    [Arguments("from b in Book lock | to read select b")]
    [Arguments("from b in Book order by b.id take 1 lock | to read select b")]
    [Arguments("from b in Book where count(b.tags) > 1 lock | to read select b")]
    [Arguments("from b in Book lock b to | select b")]
    [Arguments("from b in Book lock b to delete | select b")]
    [Arguments("from b in Book lock b.| to delete select b")]
    [Arguments("from b in Book join w in b.writer lock | to keep select b")]
    [Arguments("from c in Chapter join b in c.book lock b.| to keep select c")]
    public async Task What_is_offered_of_a_row_lock_is_accepted(string body)
    {
        var offered = Asked
            .At(Shop + "query q() { " + body + " }")
            .Items.Where(x =>
                x.Label is "skip locked" or "nowait"
                || body.Contains("lock |", StringComparison.Ordinal)
                || body.Contains(".|", StringComparison.Ordinal)
                || body.Contains("to |", StringComparison.Ordinal)
            )
            .ToList();

        var refusals = offered.SelectMany(x =>
            ErrorsOf(Shop + "query q() { " + body.Replace("|", x.Label) + " }")
        );

        await Assert.That(offered).IsNotEmpty();
        await Assert.That(refusals).IsEmpty();
    }

    [Test]
    public async Task A_row_lock_names_the_rows_that_surely_exist()
    {
        const string Joined =
            "from b in Book join w in b.writer " + "left join o in Writer on o.id == b.id ";

        var first = Query(Joined + "lock | select b");
        var second = Query(Joined + "lock w to update lock | select b");

        await Assert.That(first).IsEquivalentTo(["b", "w"]);
        await Assert.That(second).IsEquivalentTo(["b"]);
    }

    [Test]
    public async Task A_project_of_sqlite_alone_is_offered_no_row_lock()
    {
        var settings = RepositoryProjects.Settings with { Database = TargetDatabase.Sqlite };
        const string Body = "query q() { from b in Book | }";
        var labels = Asked.At(Shop + Body, settings).Items.Select(x => x.Label).ToList();

        await Assert.That(labels).Contains("where");
        await Assert.That(labels.Intersect(Locks)).IsEmpty();
    }

    [Test]
    public async Task Null_is_offered_where_a_value_is_assigned_and_not_in_a_comparison()
    {
        var assigned = Asked.Labels(
            Shop + "mutation m() { update Book b where b.id == 1 set { b.title = | } }"
        );
        var compared = Query("from b in Book where b.title == | select b");

        await Assert.That(assigned).Contains("null");
        await Assert.That(compared).DoesNotContain("null");
    }

    // A branch of a '?:' that is the value assigned takes 'null' too (052).
    [Test]
    [Arguments("b.title = b.id == 1 ? |")]
    [Arguments("b.title = b.id == 1 ? \"x\" : |")]
    [Arguments("b.title = b.id == 1 ? \"x\" : b.id == 2 ? |")]
    public async Task Null_is_offered_in_a_branch_of_an_assigned_value(string assignment)
    {
        var labels = Asked.Labels(
            Shop + $"mutation m() {{ update Book b where b.id == 1 set {{ {assignment} }} }}"
        );

        await Assert.That(labels).Contains("null");
    }

    [Test]
    [Arguments("b.title += |")]
    [Arguments("b.id = b.title == \"x\" ? |")]
    [Arguments("b.pages[\"a\"] = |")]
    [Arguments("b.id = |")]
    [Arguments("b.chapters = |")]
    [Arguments("b.writer = |")]
    public async Task Null_is_not_offered_where_it_is_refused(string assignment)
    {
        var labels = Asked.Labels(
            Shop + $"mutation m() {{ update Book b where b.id == 1 set {{ {assignment} }} }}"
        );

        await Assert.That(labels).DoesNotContain("null");
    }

    // 'a.x ??= value' takes what the long form takes after its '??' (078), and no 'null'.
    [Test]
    [Arguments("|")]
    [Arguments("b.|")]
    [Arguments("name ?? |")]
    public async Task The_value_after_a_fallback_assignment_is_completed_as_a_fallback_is(
        string typed
    )
    {
        var shorthand = Asked.Labels(
            Shop
                + $"mutation m(name: String) {{ update Book b where b.id == 1 set {{ b.title ??= {typed} }} }}"
        );

        var longForm = Asked.Labels(
            Shop
                + $"mutation m(name: String) {{ update Book b where b.id == 1 set {{ b.title = b.title ?? {typed} }} }}"
        );

        await Assert.That(shorthand).IsNotEmpty();
        await Assert.That(shorthand).IsEquivalentTo(longForm);
        await Assert.That(shorthand).DoesNotContain("null");
    }

    [Test]
    [Arguments("query q(sku: |) { from b in Book select b }")]
    [Arguments("query q(name: String? = null, sku: |) { from b in Book select b }")]
    [Arguments("query q(skus: List<|>) { from b in Book select b }")]
    public async Task A_scalar_without_a_csharp_type_types_a_parameter(string unit)
    {
        await Assert.That(Asked.Labels(Shop + unit)).Contains("Sku");
    }

    [Test]
    [Arguments("query q(p: Int? |) { from b in Book select b }", "= null")]
    [Arguments("query q(p: Int? = |) { from b in Book select b }", "null")]
    [Arguments("query q(p: Bool = |) { from b in Book select b }", "true,false")]
    [Arguments("query q(p: Bool? = |) { from b in Book select b }", "null,true,false")]
    [Arguments("query q(p: Int = |) { from b in Book select b }", "")]
    [Arguments("query q(p: Int |) { from b in Book select b }", "")]
    [Arguments("mutation m(p: Int? |) { delete Book b where b.id == 1 }", "")]
    [Arguments("mutation m(p: Int? = |) { delete Book b where b.id == 1 }", "")]
    public async Task A_parameter_is_offered_what_it_may_be_when_left_out(
        string unit,
        string expected
    )
    {
        string[] defaults = ["= null", "null", "true", "false"];
        var labels = Asked.Labels(Shop + unit);

        await Assert
            .That(labels.Where(defaults.Contains))
            .IsEquivalentTo(expected.Split(',', StringSplitOptions.RemoveEmptyEntries));

        await Assert.That(labels).DoesNotContain("optional");
    }

    [Test]
    public async Task A_when_is_offered_every_parameter_that_may_be_missing()
    {
        var labels = Asked.Labels(
            Shop
                + "query q(id: Int, a: Int?, b: Int? = null, c: Int = 1, d: Int? = 2) { from b in Book where b.id == a when | select b }"
        );

        await Assert.That(labels).IsEquivalentTo(["a", "b", "d"]);
    }

    [Test]
    public async Task A_when_of_a_mutation_is_offered_no_parameter()
    {
        var labels = Asked.Labels(
            Shop + "mutation m(a: Int?) { delete Book b where b.id == 1 when | }"
        );

        await Assert.That(labels).DoesNotContain("a");
    }

    [Test]
    [Arguments("\"n > 1\", |", "name,language")]
    [Arguments("n > 1, |", "name,language")]
    [Arguments("n > 1, name: \"x\", |", "language")]
    [Arguments("n > 1, name: \"x\", language: \"goql\", |", "")]
    public async Task A_check_is_offered_the_names_that_it_does_not_have(
        string written,
        string expected
    )
    {
        var ofMember = Asked.Labels(
            $"module shop\nentity P {{ id: Int @primary; n: Int @check({written}) }}"
        );

        var ofEntity = Asked.Labels(
            $"module shop\nentity P {{ id: Int @primary; n: Int; rules {{ postgres::check({written}) }} }}"
        );

        var names = expected.Split(',', StringSplitOptions.RemoveEmptyEntries);

        await Assert.That(ofMember).IsEquivalentTo(names);
        await Assert.That(ofEntity).IsEquivalentTo(names);
    }

    [Test]
    [Arguments("|")]
    [Arguments("n > 1 && |")]
    public async Task The_condition_of_a_check_is_offered_the_members_alone(string written)
    {
        var labels = Asked.Labels(
            $"module shop\nentity P {{ id: Int @primary; n: Int; rules {{ check({written}) }} }}"
        );

        await Assert.That(labels).Contains("n");
        await Assert.That(labels).DoesNotContain("name").And.DoesNotContain("language");
    }

    [Test]
    public async Task An_alias_of_a_list_of_a_scalar_types_a_parameter()
    {
        var labels = Asked.Labels(
            Shop + "alias Skus = List<Sku>\nquery q(skus: |) { from b in Book select b }"
        );

        var refusals = ErrorsOf(
            Shop
                + "alias Skus = List<Sku>\n"
                + "query q(skus: Skus) { from b in Book where b.sku in skus select b }"
        );

        await Assert.That(labels).Contains("Skus");
        await Assert.That(refusals).IsEmpty();
    }

    [Test]
    [Arguments("hull(b.title)")]
    [Arguments("shop::hull(b.title)")]
    public async Task The_result_of_a_function_is_taken_where_its_type_is(string call)
    {
        var labels = Asked.Labels(
            Shop
                + "function hull(a: String?): String = \"hull\"\n"
                + $"query q() {{ from b in Book let made = {call}; where trim(|) select b }}"
        );

        await Assert.That(labels).Contains("made");
    }

    [Test]
    [Arguments("function f(a: String @|): Int = \"f\"")]
    [Arguments("function f(a: String): String @| = \"f\";")]
    public async Task A_column_type_is_offered_to_a_value_of_a_function(string function)
    {
        await Assert
            .That(Asked.Labels("module shop\n" + function))
            .IsEquivalentTo(["postgres::column_type"]);
    }

    [Test]
    public async Task The_column_type_of_a_member_offers_force()
    {
        var labels = Asked.Labels(
            "module shop\nentity P { id: Int @primary; n: Int @postgres::column_type(\"bigint\", |) }"
        );

        await Assert.That(labels).Contains("force");
    }

    private static IReadOnlyList<string> ErrorsOf(string text) =>
        [
            .. ProjectCheck
                .Run([new ProjectFile("/sample/a.goql", text)], RepositoryProjects.Settings)
                .Diagnostics.Where(x => x.IsError)
                .Select(x => $"{x.Descriptor.Id} {x.Message}"),
        ];

    private static IReadOnlyList<string> Mutation(string body) =>
        Asked.Labels(Shop + "mutation m() { " + body + " }");

    private static IReadOnlyList<string> Query(string body) =>
        Asked.Labels(Shop + "query q() { " + body + " }");

    // A default calls a function of the module where it is written, or one that it names (066, 072).
    [Test]
    public async Task A_default_is_offered_the_functions_of_its_module_and_those_of_others_by_name()
    {
        const string product = "module shop\nentity Product { id: Uuid @primary @default(|) }";

        var ofTheModule = Asked.Labels(
            product,
            "module shop\nfunction new_id(): Uuid = postgres::\"gen_random_uuid\""
        );
        var ofAnother = Asked.Labels(
            product,
            "module audit\nfunction new_id(): Uuid = postgres::\"gen_random_uuid\""
        );

        await Assert.That(ofTheModule).Contains("new_id").And.DoesNotContain("now");
        await Assert.That(ofAnother).Contains("audit.new_id").And.DoesNotContain("new_id");
    }

    [Test]
    [Arguments("id: Uuid @primary @default(audit.|);", "new_id")]
    [Arguments("id: Int @primary; rank: Int @default(audit.|);", "next_int")]
    [Arguments("id: Int @primary; rank: Int? @default(audit.|);", "maybe_int next_int")]
    [Arguments("id: Int @primary; rank: Unknown @default(audit.|);", "maybe_int new_id next_int")]
    public async Task After_a_module_a_default_is_offered_its_functions_that_fit_the_member(
        string members,
        string functions
    )
    {
        var offered = Asked.Labels(
            $"module shop\nentity Product {{ {members} }}",
            """
            module audit
            function new_id(): Uuid = postgres::"gen_random_uuid"
            function next_int(): Int = "next_int"
            function maybe_int(): Int? = "maybe_int"
            """
        );

        await Assert.That(offered).IsEquivalentTo(functions.Split(' '));
    }

    // The type asks for nothing that the module has, and what another one declares changes nothing of it.
    [Test]
    [Arguments("rank: Int @default(audit.|);")]
    [Arguments("made: DateTime @default(audit.|);")]
    [Arguments("rank: Int @default(audit.|;")]
    [Arguments("tenant: Uuid @default(std.|);")]
    public async Task After_a_module_a_default_is_offered_nothing_when_nothing_fits(string member)
    {
        var offered = Asked.Labels(
            $"module shop\nfunction next_int(): Int = \"n\"\nentity Product {{ id: Int @primary; {member} }}",
            "module audit\nfunction new_id(): Uuid = postgres::\"gen_random_uuid\""
        );

        await Assert.That(offered).IsEmpty();
    }

    [Test]
    [Arguments("entity Product { @default(audit.|) }", "new_id")]
    [Arguments("entity Product { @default(std.|) }", "now")]
    [Arguments("entity Product { id: Int @primary; made: DateTime @default(std.|) }", "now")]
    [Arguments("entity Product { id: Int @primary; key: Uuid @default(audit.|; }", "new_id")]
    public async Task After_a_module_a_default_is_offered_what_it_has_also_in_half_written_text(
        string entity,
        string function
    )
    {
        var offered = Asked.Labels(
            "module shop\n" + entity,
            "module audit\nfunction new_id(): Uuid = postgres::\"gen_random_uuid\""
        );

        await Assert.That(offered).IsEquivalentTo([function]);
    }

    [Test]
    public async Task A_default_offers_only_values_and_functions_whose_type_fits_the_member()
    {
        const string declarations = """
            module shop

            scalar Code extending String
            session tenant_id: Uuid
            session small_number: Short
            session label: Code
            function new_id(): Uuid = postgres::"gen_random_uuid"
            function next_int(): Int = "next_int"
            function maybe_int(): Int? = "maybe_int"
            function make_code(): String = "make_code"
            function clock(): DateTime = "clock"

            """;

        var ofUuid = Asked.Labels(
            declarations + "entity Product { id: Int @primary; tenant: Uuid @default(|) }"
        );

        var ofInt = Asked.Labels(
            declarations + "entity Product { id: Int @primary; rank: Int @default(|) }"
        );

        var ofNullableInt = Asked.Labels(
            declarations + "entity Product { id: Int @primary; rank: Int? @default(|) }"
        );

        var ofScalar = Asked.Labels(
            declarations + "entity Product { id: Int @primary; code: Code @default(|) }"
        );

        var ofDateTime = Asked.Labels(
            declarations + "entity Product { id: Int @primary; created: DateTime @default(|) }"
        );

        var ofSessionPrefix = Asked.Labels(
            declarations + "entity Product { id: Int @primary; tenant: Uuid @default(session.|) }"
        );

        await Assert.That(ofUuid).IsEquivalentTo(["new_id", "session.tenant_id"]);
        await Assert.That(ofInt).IsEquivalentTo(["next_int", "session.small_number"]);

        await Assert
            .That(ofNullableInt)
            .IsEquivalentTo(["maybe_int", "next_int", "session.small_number"]);

        await Assert.That(ofScalar).IsEquivalentTo(["make_code", "session.label"]);
        await Assert.That(ofDateTime).IsEquivalentTo(["clock", "now"]);
        await Assert.That(ofSessionPrefix).IsEquivalentTo(["tenant_id"]);
    }

    [Test]
    [Arguments("entity Product { id: Int @primary; item: Unknown @default(|) }")]
    [Arguments("entity Product { @default(|) }")]
    public async Task A_default_of_a_member_without_a_known_type_keeps_every_function_and_session_value(
        string entity
    )
    {
        const string declarations = """
            module shop

            session tenant_id: Uuid
            session label: String
            function new_id(): Uuid = postgres::"gen_random_uuid"
            function next_int(): Int = "next_int"

            """;

        var offered = Asked.Labels(declarations + entity);

        await Assert
            .That(offered)
            .IsEquivalentTo(["new_id", "next_int", "session.label", "session.tenant_id", "now"]);
    }

    [Test]
    [Arguments("entity Product { id: Int @primary; item: Unknown @default(session.|) }")]
    [Arguments("entity Product { @default(session.|) }")]
    public async Task A_session_default_of_a_member_without_a_known_type_keeps_every_session_value(
        string entity
    )
    {
        const string declarations = """
            module shop

            session tenant_id: Uuid
            session label: String

            """;

        var offered = Asked.Labels(declarations + entity);

        await Assert.That(offered).IsEquivalentTo(["label", "tenant_id"]);
    }

    [Test]
    public async Task A_default_offers_the_functions_of_another_module_that_fit_the_member()
    {
        const string declarations = """
            module audit
            function new_id(): Uuid = postgres::"gen_random_uuid"
            function next_int(): Int = "next_int"
            """;

        var offered = Asked.Labels(
            "module shop; entity Product { id: Int @primary; tenant: Uuid @default(|) }",
            declarations
        );

        await Assert.That(offered).IsEquivalentTo(["audit.new_id"]);
    }

    // Its arguments are literals, so that nothing with a name is taken there.
    [Test]
    [Arguments("|")]
    [Arguments("\"ab\", |")]
    public async Task The_call_of_a_default_is_offered_no_argument(string arguments)
    {
        var offered = Asked.Labels(
            "module shop\nsession code: String\nfunction repeated(value: String, times: Int): String = \"repeat\"\n"
                + $"entity Product {{ id: Int @primary; code: String @default(repeated({arguments})) }}"
        );

        await Assert.That(offered).IsEmpty();
    }

    private const string Tagged = """
        module app

        entity Crate {
            id: Int @primary
            name: String
            tags: Set<String>
            seen: Set<DateTime>
        }

        """;

    private const string Looking =
        "query q(tag: String, tags: List<String>) { from c in Crate where ";

    // 'in' takes a list, or a member that a name starts.
    [Test]
    public async Task What_is_no_collection_is_not_offered_after_in()
    {
        var labels = Asked.Labels(Tagged + Looking + "c.name in |");

        await Assert.That(labels).Contains("tags").And.Contains("c");
        await Assert.That(labels).DoesNotContain("tag").And.DoesNotContain("now");
    }

    [Test]
    public async Task A_function_of_another_type_is_not_offered_to_be_looked_for()
    {
        var texts = Asked.Labels(Tagged + Looking + "| in c.tags");
        var instants = Asked.Labels(Tagged + Looking + "| in c.seen");

        await Assert.That(texts).Contains("tag").And.DoesNotContain("now");
        await Assert.That(instants).Contains("now");
    }

    // One that may be missing is a value of what may be missing alone (052).
    [Test]
    [Arguments("a.id = |", false)]
    [Arguments("a.note = |", true)]
    public async Task A_parameter_that_may_be_missing_is_offered_where_nothing_is_required(
        string written,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            "module app; entity A { id: Int @primary; note: Int? } "
                + $"mutation m(given: Int, kept: Int?) {{ insert A a {{ {written} }} }}"
        );

        await Assert.That(labels).Contains("given");
        await Assert.That(labels.Contains("kept")).IsEqualTo(isOffered);
    }

    // An instant and a wall-clock time are no value of each other (ORM048).
    [Test]
    [Arguments("insert A a { a.at = |", "instant", "wall")]
    [Arguments("insert A a { a.local = |", "wall", "instant")]
    [Arguments("insert A a { a.named = |", "instant", "wall")]
    [Arguments("update A a where a.id == 1 set { a.local = |", "wall", "instant")]
    [Arguments("update A a where a.id == 1 set { a.later ??= |", "wall", "instant")]
    [Arguments("insert A a { a.due.at = |", "wall", "instant")]
    [Arguments(
        "insert A a matched by a.id { a.at = instant } else update { a.local = |",
        "wall",
        "instant"
    )]
    public async Task A_parameter_of_the_other_kind_of_time_is_not_offered_to_be_assigned(
        string written,
        string offered,
        string leftOut
    )
    {
        var labels = Asked.Labels(Times + written);

        await Assert.That(labels).Contains(offered).And.Contains("text");
        await Assert.That(labels).DoesNotContain(leftOut).And.DoesNotContain("named_" + leftOut);
        await Assert.That(labels).Contains("named_" + offered);
    }

    [Test]
    [Arguments("a.at == | set { a.local = wall }", "instant", "wall")]
    [Arguments("a.local == | set { a.local = wall }", "wall", "instant")]
    [Arguments("a.named != | set { a.local = wall }", "instant", "wall")]
    [Arguments("a.due.at >= |", "wall", "instant")]
    [Arguments("a.id == 1 && a.at < |", "instant", "wall")]
    [Arguments("| == a.at set { a.local = wall }", "instant", "wall")]
    [Arguments("| > a.local set { a.local = wall }", "wall", "instant")]
    [Arguments("(| == a.named) && a.id == 1 set { a.local = wall }", "instant", "wall")]
    [Arguments("inst| == a.local set { a.local = wall }", "wall", "instant")]
    [Arguments("named_instant == |", "instant", "wall")]
    [Arguments("| == named_wall set { a.local = wall }", "wall", "instant")]
    public async Task A_parameter_of_the_other_kind_of_time_is_not_offered_to_be_compared(
        string condition,
        string offered,
        string leftOut
    )
    {
        var labels = Asked.Labels(Times + "update A a where " + condition);

        await Assert.That(labels).Contains(offered).And.Contains("named_" + offered);
        await Assert.That(labels).Contains("text").And.Contains("a");
        await Assert.That(labels).DoesNotContain(leftOut).And.DoesNotContain("named_" + leftOut);
    }

    [Test]
    public async Task A_comparison_that_is_assigned_is_held_to_what_is_compared()
    {
        var labels = Asked.Labels(Times + "update A a where a.id == 1 set { a.done = | == a.at }");

        await Assert.That(labels).Contains("instant").And.DoesNotContain("wall");
        await Assert.That(labels).Contains("maybe");
    }

    [Test]
    [Arguments("a.at == |", "session.seen,stamped", "session.opened,walled")]
    [Arguments("a.local == |", "session.opened,walled", "session.seen,stamped")]
    public async Task A_function_and_a_session_value_of_the_other_time_are_left_out(
        string written,
        string offered,
        string leftOut
    )
    {
        var labels = Asked.Labels(Times + "update A a where " + written);

        await Assert.That(labels.Intersect(offered.Split(','))).Count().IsEqualTo(2);
        await Assert.That(labels.Intersect(leftOut.Split(','))).IsEmpty();
    }

    [Test]
    [Arguments("where a.at == |", true)]
    [Arguments("where a.local == |", false)]
    [Arguments("where a.id == 1 set { a.at = |", true)]
    [Arguments("where a.id == 1 set { a.local = |", false)]
    public async Task The_clock_is_offered_for_an_instant_alone(string written, bool isOffered)
    {
        var labels = Asked.Labels(Times + "update A a " + written);

        await Assert.That(labels.Contains("now")).IsEqualTo(isOffered);
    }

    [Test]
    [Arguments("a.at == b.|", "at,named", "local,later")]
    [Arguments("a.local == b.|", "local,later", "at,named")]
    [Arguments("a.named == b.lo|", "at,named", "local,later")]
    [Arguments("a.at == b.due.|", "", "at")]
    [Arguments("b.| == a.at select a", "at,named", "local,later")]
    [Arguments("b.| == a.local && a.id == 1 select a", "local,later", "at,named")]
    public async Task A_member_of_the_other_kind_of_time_is_not_offered_to_be_compared(
        string condition,
        string offered,
        string leftOut
    )
    {
        var labels = Asked.Labels(
            Times + "} query q() { from a in A join b in A on a.id == b.id where " + condition
        );

        await Assert.That(labels.Intersect(leftOut.Split(','))).IsEmpty();

        await Assert
            .That(labels.Intersect(["at", "named", "local", "later"]))
            .IsEquivalentTo(offered.Split(',', StringSplitOptions.RemoveEmptyEntries));
    }

    // What is not the whole side of a comparison may be of any type.
    [Test]
    [Arguments("a.id == 1 && |")]
    [Arguments("a.at == instant && |")]
    [Arguments("a.id == |")]
    [Arguments("a.at == (a.id == 1 ? |")]
    public async Task Both_kinds_of_time_are_offered_where_neither_is_compared(string condition)
    {
        var labels = Asked.Labels(Times + "update A a where " + condition);

        await Assert.That(labels).Contains("instant").And.Contains("wall");
    }

    // Only a member is tested for 'null', in a policy as in a check.
    [Test]
    [Arguments("| is null", false)]
    [Arguments("| == owner", true)]
    public async Task A_session_value_is_offered_where_it_may_be_compared(
        string condition,
        bool isOffered
    )
    {
        var labels = Asked.Labels(
            "module app; session member: Int; "
                + $"entity A {{ id: Int @primary; owner: Int?; rules {{ postgres::policy({condition}) }} }}"
        );

        await Assert.That(labels.Contains("session.member")).IsEqualTo(isOffered);
    }
}
