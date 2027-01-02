using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>select one</c> and <c>returning one</c>: one row at most, which the build proves (114).</summary>
public sealed class OneRowTests
{
    private const string Schema = """
        module shop

        @pure function slug(text: String, separator: String): String = "slug"

        function token(text: String): String = "token"

        entity Author {
            id: Uuid @primary
            email: String @unique
            name: String
            alias: String? @unique
            nickname: String?
            born: Int
            books: Bag<Book>
        }

        extension Author { handle { this.name + "!" } }

        extension Book { short_code { lower(this.title) + "#" } }

        entity Book {
            id: Long @primary
            author: Author
            title: String
            year: Int
            edition: Int
            isArchived: Bool
            slot: String?
            tags: Set<String>

            rules {
                unique(author, year)
                unique(title, where: isArchived == false)
                unique(slug(title, "-"))
                unique(short_code)
                unique(slot, edition, distinct_nulls: false)
            }
        }

        entity Line {
            order: Long
            number: Int
            text: String

            rules {
                primary(order, number)
            }
        }

        entity Note {
            id: Long @primary
            line: Line @unique
            text: String
        }

        entity Visit { page: String; at: Long }

        entity Seat { room: Int; id: Int; rules { primary(room, id) } }

        entity Desk {
            id: Long @primary
            room: Int
            seat: Seat? by (room shared, id)
            label: String?

            rules {
                unique(room, label, distinct_nulls: false)
            }
        }

        entity Guest { id: Uuid @primary; mail: String @postgres::column_type("citext") }

        @pure function folded(text: String): String @postgres::column_type("citext") = "folded"

        view Titles { from b in Book select { b.id; b.title } }
        """;

    [Test]
    // The primary key and a unique member, in each way that a value may be given.
    [Arguments("from a in Author where a.id == id select one a")]
    [Arguments("from a in Author where id == a.id select one a")]
    [Arguments("from a in Author where (a.id == id) && a.born > year select one a")]
    [Arguments("from a in Author where a.born > year where a.email == text select one a")]
    [Arguments("from a in Author where a.email == \"ada@example.com\" select one a")]
    [Arguments("from a in Author where a.alias == text select one a")]
    [Arguments("from a in Author where a.email == slug(text, \"-\") select one a")]
    [Arguments("let wanted = text from a in Author where a.email == wanted select one a")]
    [Arguments("let wanted = token(text) from a in Author where a.email == wanted select one a")]
    [Arguments("from a in Author let mail = a.email where mail == text select one a")]
    // A key of several members, and one of a reference.
    [Arguments("from b in Book where b.author == author && b.year == year select one b")]
    [Arguments("from b in Book where b.author.id == id where b.year == year select one b")]
    [Arguments("from l in Line where l.order == order && l.number == year select one l")]
    [Arguments("from n in Note where n.line.order == order && n.line.number == year select one n")]
    // An index over a call, and one of some rows.
    [Arguments("from b in Book where slug(b.title, \"-\") == text select one b")]
    [Arguments("from b in Book where b.title == text && b.isArchived == false select one b")]
    [Arguments("from b in Book where b.short_code == text select one b")]
    [Arguments(
        "from b in Book let code = b.short_code where code == text && code != \"\" select one { b.id; code }"
    )]
    [Arguments("from b in Book where lower(b.title) + \"#\" == text select one b")]
    // Nulls that are one value.
    [Arguments("from b in Book where b.slot is null && b.edition == year select one b")]
    [Arguments("from d in Desk where d.room == year && d.label is null select one d")]
    [Arguments("from d in Desk where d.seat.room == year && d.label is null select one d")]
    // A page of one.
    [Arguments("from a in Author order by a.born take 1 select one a")]
    [Arguments("from a in Author order by a.born skip 2 take 1 select one a")]
    [Arguments("from a in Author order by a.born take 1 where a.born > year select one a")]
    [Arguments("from t in Titles order by t.id take 1 select one t")]
    [Arguments("from v in Visit order by v.at take 1 select one v")]
    [Arguments(
        "from b in Book group b by b.year into g order by g.year take 1 select one { g.year; n = count(g) }"
    )]
    [Arguments(
        "from b in Book order by b.id take 1 join a in b.author select one { b.id; a.name }"
    )]
    // Joins that find one row at most.
    [Arguments("from b in Book join a in b.author where b.id == order select one { b.id; a.name }")]
    [Arguments(
        "from b in Book left join a in b.author where b.id == order select one { b.id; a?.name }"
    )]
    [Arguments(
        "from a in Author join b in a.books on b.year == year where a.id == id select one { b.id; a.name }"
    )]
    [Arguments(
        "from n in Note join b in Book on b.id == n.id where b.id == order select one { n.text; b.title }"
    )]
    [Arguments("from b in Book where b.id == order select one { b.title; who = b.author.name }")]
    public async Task A_query_held_to_one_row_gives_it_or_null(string body)
    {
        var run = Driver(Query(body));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains("?> Q(");
        await Assert.That(Code(run)).Contains("QuerySingleOrDefaultAsync");
        await Assert.That(Code(run)).DoesNotContain("QueryListAsync");
    }

    // A member that the table keeps (116) is a column, and the key is over that.
    [Test]
    [Arguments("from b in Book where b.short_code == text select one b", "unique(short_code)")]
    [Arguments(
        "from b in Book let code = b.short_code where code == text select one { b.id; code }",
        "unique(short_code)"
    )]
    [Arguments(
        "from b in Book where b.short_code == text && b.edition == year select one b",
        "unique(short_code, edition)"
    )]
    [Arguments(
        "from b in Book where b.short_code == text && b.slot == text select one b",
        "unique(slot, short_code, distinct_nulls: false)"
    )]
    [Arguments(
        "from b in Book where b.short_code == text && b.isArchived == false select one b",
        "unique(short_code, where: isArchived == false)"
    )]
    public async Task A_key_over_a_member_that_the_table_keeps_gives_it_or_null(
        string body,
        string rule
    )
    {
        var run = DriverOver(Kept(rule), Query(body));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains("QuerySingleOrDefaultAsync");
    }

    [Test]
    [Arguments("update Book b where b.short_code == text set { b.year = 1 }")]
    [Arguments("delete Book b where b.short_code == text")]
    public async Task A_write_by_a_key_over_a_member_that_the_table_keeps_gives_it_or_null(
        string write
    )
    {
        var units = $"mutation m(text: String) {{ {write} returning one b }}";
        var run = DriverOver(Kept("unique(short_code)"), units);

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains("?> M(");
    }

    [Test]
    [Arguments(
        "from a in Author select one a",
        "rows of 'Author'",
        "compare a key of 'Author', as 'id', with '=='"
    )]
    [Arguments(
        "from a in Author where a.name == text select one a",
        "rows of 'Author'",
        "declare 'name' of 'Author' '@unique' if no two rows have the same"
    )]
    [Arguments(
        "from a in Author where a.email != text select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.email == text || a.id == id select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where !(a.email == text) select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.email == missing when missing select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.id == id or where a.email == missing when missing select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.email in several select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.email in [\"a\", \"b\"] select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.email == a.name select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.email == token(text) select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author where a.alias is null select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author order by a.born take year select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author order by a.born take 2 select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author order by a.born skip 1 select one a",
        "rows of 'Author'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book where b.author == author select one b",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from l in Line where l.order == order select one l",
        "rows of 'Line'",
        "as 'order' and 'number'"
    )]
    [Arguments(
        "from n in Note where n.line.order == order select one n",
        "rows of 'Note'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book where b.title == text select one b",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book where b.title == text && b.isArchived == true select one b",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book where b.title == text && (b.isArchived == false || b.year == year) select one b",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book where slug(b.title, \"_\") == text select one b",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from d in Desk where d.seat.room is null && d.label is null select one d",
        "rows of 'Desk'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book where b.slot is null select one b",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author join b in a.books where a.id == id select one { b.id; a.name }",
        "rows of 'Book'",
        "in the 'on' of 'b'"
    )]
    [Arguments(
        "from a in Author left join b in a.books where a.id == id select one { b?.id; a.name }",
        "rows of 'Book'",
        "in the 'on' of 'b'"
    )]
    [Arguments(
        "from b in Book left join a in b.author on b.id == order select one { b.id; a?.name }",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from b in Book join a in b.author select one { b.id; a.name }",
        "rows of 'Book'",
        "compare a key"
    )]
    [Arguments(
        "from a in Author order by a.born take 1 join b in a.books select one { b.id; a.name }",
        "rows of 'Book'",
        "in the 'on' of 'b'"
    )]
    [Arguments(
        "from b in Book where b.id == order group b by b.year into g select one { g.year; n = count(g) }",
        "groups",
        "a group has no key, so write 'order by … take 1'"
    )]
    [Arguments(
        "from t in Titles where t.id == order select one t",
        "rows of 'Titles'",
        "a view has no key"
    )]
    [Arguments(
        "from e in (from b in Book select { b.id }) where e.id == order select one e",
        "rows",
        "what a query gives has no key"
    )]
    [Arguments(
        "from e in (from b in Book select { b.id }) also (from n in Note select { n.id }) where e.id == order select one e",
        "rows",
        "what a query gives has no key"
    )]
    [Arguments(
        "from v in Visit where v.page == text select one v",
        "rows of 'Visit'",
        "declare 'page' of 'Visit' '@unique'"
    )]
    // A value that the database compares without the case finds several texts that the key tells apart.
    [Arguments(
        "let wanted = min(from g in Guest select g.mail) from a in Author where a.email == wanted select one a",
        "rows of 'Author'",
        "compare a key of 'Author'"
    )]
    [Arguments(
        "from a in Author where a.email == folded(text) select one a",
        "rows of 'Author'",
        "compare a key of 'Author'"
    )]
    [Arguments(
        "let wanted = folded(text) from a in Author where a.email == wanted select one a",
        "rows of 'Author'",
        "compare a key of 'Author'"
    )]
    [Arguments(
        "from v in Visit select one v",
        "rows of 'Visit'",
        "declare '@unique' the member of 'Visit' that tells its rows apart"
    )]
    public async Task A_query_that_may_give_several_rows_is_refused_at_the_word(
        string body,
        string rows,
        string advice
    )
    {
        var source = Query(body);
        var found = Found(Driver(source));

        await Assert
            .That(string.Join("\n", found.Select(x => $"{x.Id} {Message(x)}")))
            .StartsWith("ORM707");
        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(Written(source, found[0])).IsEqualTo("one");

        var message = Message(found[0]);

        await Assert
            .That(message)
            .StartsWith($"Query 'q' may give several {rows}, and 'one' takes one at most; ");

        await Assert.That(message).Contains(advice);
        await Assert.That(message).EndsWith("write 'order by … take 1', or leave 'one' out");
    }

    [Test]
    [Arguments(
        "query q(id: Uuid) { select one id }",
        "a query without 'from' gives one result already"
    )]
    [Arguments(
        "query q() { select one { a = 1 } }",
        "a query without 'from' gives one result already"
    )]
    [Arguments(
        "stream query q(id: Uuid) { from a in Author where a.id == id select one a }",
        "gives its rows as they are read"
    )]
    [Arguments(
        "query q(id: Uuid) { from a in Author where a.id == id select distinct one a }",
        "one row is distinct already"
    )]
    [Arguments(
        "query q(id: Uuid) { from a in Author where any(from b in Author where b.id == id select one b) select a }",
        "what reads this query takes its rows"
    )]
    [Arguments(
        "query q(id: Uuid) { from a in Author select { a.id; n = count(from b in Book where b.id == 1 select one b) } }",
        "what reads this query takes its rows"
    )]
    [Arguments(
        "query q() { from e in (from b in Book where b.id == 1 select one { b.id }) select e }",
        "what reads this query takes its rows"
    )]
    [Arguments(
        "query q() { from a in Author let last = (from b in a.books where b.id == 1 select one b) select { a.id; last } }",
        "what reads this query takes its rows"
    )]
    [Arguments(
        "view One { from b in Book where b.id == 1 select one { b.id } }",
        "a view is a set of rows"
    )]
    [Arguments(
        "mutation m(id: Uuid) { insert Author a { a.id = id; a.email = \"e\"; a.name = \"n\"; a.born = 1 } returning one a }",
        "an 'insert' writes one row"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Author a matched by a.id == id { a.name = \"n\" } else insert same { a.id = id; a.email = \"e\"; a.born = 1 } returning one a }",
        "an 'update … matched by' writes one row"
    )]
    public async Task The_word_is_refused_where_there_is_no_choice(string unit, string reason)
    {
        var found = Found(Driver(unit));

        await Assert
            .That(string.Join("\n", found.Select(x => $"{x.Id} {Message(x)}")))
            .StartsWith("ORM708");
        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(Written(unit, found[0])).IsEqualTo("one");
        await Assert.That(Message(found[0])).StartsWith("'one' has no place here: ");
        await Assert.That(Message(found[0])).Contains(reason);
    }

    [Test]
    [Arguments("query q() { from one in Author select one }", "'select one'", "row")]
    [Arguments("query q() { from one in Author select one { id } }", "'select one'", "row")]
    [Arguments("query q(one: Int) { select one }", "'select one'", "value")]
    [Arguments(
        "query q() { from a in Author select { a.id; ids = (from b in a.books let one = b.id select one) } }",
        "'select one'",
        "value"
    )]
    [Arguments(
        "mutation m(id: Uuid) { delete Author one where one.id == id returning one }",
        "'returning one'",
        "row"
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { delete Author a where a.id == id returning one }",
        "'returning one'",
        "value"
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { atomic { delete Author a where a.id == id returning one\n update Author b where b.id == id set { b.born = 1 } } }",
        "'returning one'",
        "value"
    )]
    [Arguments(
        "mutation m(id: Uuid) { atomic { delete Author one where one.id == id returning one\n update Author b where b.id == id set { b.born = 1 } } }",
        "'returning one'",
        "row"
    )]
    public async Task A_name_that_the_word_would_hide_is_told_of(
        string unit,
        string clause,
        string kind
    )
    {
        var found = Found(Driver(unit));

        await Assert
            .That(string.Join("\n", found.Select(x => $"{x.Id} {Message(x)}")))
            .StartsWith("ORM709");
        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(Written(unit, found[0])).IsEqualTo("one");

        await Assert
            .That(Message(found[0]))
            .IsEqualTo(
                $"{clause} asks for one row at most, and 'one' is also the name of a {kind} here; give the {kind} another name"
            );
    }

    [Test]
    [Arguments(
        "query q(id: Uuid) { from one in Author where one.id == id select one one }",
        "ValueTask<global::Shop.Author?>"
    )]
    [Arguments(
        "query q(id: Uuid) { from one in Author where one.id == id select { one.id } }",
        "IReadOnlyList<QResult>"
    )]
    [Arguments(
        "query q(one: Uuid) { from a in Author where a.id == one select one a }",
        "ValueTask<global::Shop.Author?>"
    )]
    [Arguments("query q(one: Int) { select one + 1 }", "ValueTask<int>")]
    [Arguments(
        "query q() { from a in Author select { a.id; ids = (from one in a.books select one.id) } }",
        "IReadOnlyList<QResult>"
    )]
    [Arguments(
        "mutation q(id: Uuid) { delete Author one where one.id == id returning one.id }",
        ""
    )]
    public async Task The_name_is_free_where_it_says_one_thing(string unit, string result)
    {
        var run = Driver(unit);

        await Assert.That(Messages(run)).IsEmpty();
        await Assert
            .That(Code(run).Replace("global::Shop.", ""))
            .Contains(result.Replace("global::Shop.", ""));
    }

    [Test]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { update Author a where a.id == id set { a.born = 10 } returning one - a.born }",
        "IReadOnlyList<int>",
        "- \"born\""
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { update Author a where a.id == id set { a.born = 10 } returning one + a.born }",
        "IReadOnlyList<int>",
        "+ \"born\""
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { insert Author a { a.id = id; a.email = \"e\"; a.name = \"n\"; a.born = 10 } returning one - a.born }",
        "ValueTask<int>",
        "- \"born\""
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { update Author a where a.id == id set { a.born = 10 } returning one one - a.born }",
        "ValueTask<int?>",
        "- \"born\""
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int?) { update Author a where a.id == id set { a.born = 10 } returning one is null }",
        "IReadOnlyList<bool>",
        "IS NULL"
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { update Author a where a.id == id set { a.born = 10 } returning one in [1, 2] }",
        "IReadOnlyList<bool>",
        "IN ($4, $5)"
    )]
    [Arguments(
        "mutation m(id: Uuid, one: Int) { update Author a where a.id == id set { a.born = 10 } returning one as Long }",
        "IReadOnlyList<long>",
        "CAST("
    )]
    [Arguments(
        "mutation m(id: Uuid, one: String) { update Author a where a.id == id set { a.born = 10 } returning one like \"a%\" }",
        "IReadOnlyList<bool>",
        "LIKE"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Author a where a.id == id set { a.born = 10 } returning one(a.born) }",
        "IReadOnlyList<int>",
        "RETURNING \"born\" + $3"
    )]
    [Arguments(
        "mutation m(id: Uuid) { insert Author a { a.id = id; a.email = \"e\"; a.name = \"n\"; a.born = 10 } returning one(a.born) }",
        "ValueTask<int>",
        "RETURNING \"born\" + $5"
    )]
    [Arguments(
        "mutation m(id: Uuid) { update Author a where a.id == id set { a.born = 10 } returning one one(a.born) }",
        "ValueTask<int?>",
        "RETURNING \"born\" + $3"
    )]
    [Arguments(
        "query q(one: Int) { from a in Author select one in [1, 2] }",
        "IReadOnlyList<bool>",
        "IN ($2, $3)"
    )]
    [Arguments(
        "query q(one: Int?) { from a in Author select one is null }",
        "IReadOnlyList<bool>",
        "IS NULL"
    )]
    [Arguments(
        "query q(one: Int) { from a in Author select one as Long }",
        "IReadOnlyList<long>",
        "CAST("
    )]
    [Arguments(
        "query q(one: String) { from a in Author select one like \"a%\" }",
        "IReadOnlyList<bool>",
        "LIKE"
    )]
    [Arguments(
        "query q(one: Int) { from a in Author select one not in [1, 2] }",
        "IReadOnlyList<bool>",
        "NOT IN ($2, $3)"
    )]
    [Arguments(
        "query q() { from a in Author let one = a.name select one like \"a%\" }",
        "IReadOnlyList<bool>",
        "LIKE"
    )]
    [Arguments(
        "query q(one: Int) { from a in Author select one - a.born }",
        "IReadOnlyList<int>",
        "- \"a\".\"born\""
    )]
    public async Task A_parameter_let_or_function_named_one_is_read_as_a_value(
        string unit,
        string result,
        string sqlPart
    )
    {
        var schema = unit.Contains("one(a.born)", StringComparison.Ordinal)
            ? Schema + "\nfunction one(x: Int) { x + 1 }"
            : Schema;

        var run = DriverOver(schema, unit);

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains(result).And.Contains(sqlPart);
    }

    [Test]
    public async Task The_sql_is_that_of_the_query_without_the_word()
    {
        string[] bodies =
        [
            "from a in Author where a.id == id select {0}a",
            "from a in Author where a.id == id select {0}{{ a.id; a.name }}",
            "from a in Author where a.id == id select {0}a {{ name; books: {{ title }} }}",
            "from b in Book order by b.id take 1 select {0}{{ b.id; who = b.author.name }}",
        ];

        foreach (var body in bodies)
        {
            var run = Driver(Query(string.Format(CultureInfo.InvariantCulture, body, "one ")));
            var with = Code(run);
            var without = Code(
                Driver(Query(string.Format(CultureInfo.InvariantCulture, body, "")))
            );

            await Assert.That(Messages(run)).IsEmpty();
            await Assert.That(Sql(with)).IsEquivalentTo(Sql(without));
        }

        await Assert
            .That(Sql(Code(Driver(Query("from a in Author where a.id == id select one a.email")))))
            .IsEquivalentTo(
                Sql(Code(Driver(Query("from a in Author where a.id == id select { a.email }"))))
            );
    }

    [Test]
    [Arguments("a.id", "ValueTask<global::System.Guid?>")]
    [Arguments("a.email", "ValueTask<string?>")]
    [Arguments("a.born", "ValueTask<int?>")]
    [Arguments("a.handle", "ValueTask<string?>")]
    public async Task A_member_by_itself_gives_its_value(string member, string result)
    {
        var run = Driver(Query($"from a in Author where a.id == id select one {member}"));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains(result + " Q(");
        await Assert.That(Code(run)).DoesNotContain("record QResult");
    }

    [Test]
    public async Task A_reference_by_itself_gives_its_key()
    {
        var run = Driver(Query("from b in Book where b.id == order select one b.author"));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains("AuthorKey?> Q(");
    }

    [Test]
    public async Task An_optional_member_by_itself_cannot_say_whether_there_was_a_row()
    {
        var found = Found(Driver(Query("from a in Author where a.id == id select one a.nickname")));

        await Assert
            .That(string.Join("\n", found.Select(x => $"{x.Id} {Message(x)}")))
            .StartsWith("ORM150");

        await Assert
            .That(Message(found[0]))
            .IsEqualTo(
                "Query 'q': 'select one a.nickname' of a value that may be missing could not tell it from a row that was not found; write 'select one { a.nickname }'"
            );
    }

    [Test]
    public async Task What_a_caller_writes_compiles()
    {
        const string units = """
            query whole(email: String) { from a in Author where a.email == email select one a }
            query some(email: String) { from a in Author where a.email == email select one { a.id; a.nickname } }
            query key(email: String) { from a in Author where a.email == email select one a.id }
            query all() { from a in Author select a }
            query seen(email: String) { from a in Author where a.email == email select one a { id; name } into Seen }
            query nested(id: Uuid) { from a in Author where a.id == id select one a { name; books: { title } } }
            group authors { query first() { from a in Author order by a.born take 1 select one { a.id } } }
            """;

        const string caller = """
            public readonly record struct Seen(System.Guid Id, string Name);

            public static class Caller
            {
                public static async System.Threading.Tasks.Task Run(Goodb.Abstractions.Sessions.ISession session)
                {
                    Schema.Shop.Author? whole = await session.Whole("a");
                    Schema.Shop.Author found = await session.Whole("a") ?? throw new System.InvalidOperationException();
                    Schema.Shop.SomeResult? some = await session.Some("a");
                    System.Guid? key = await session.Key("a");
                    System.Guid sure = await session.Key("a") ?? System.Guid.Empty;
                    Seen? seen = await session.Seen("a");
                    string? name = (await session.Nested(sure))?.Books[0].Title;
                    System.Collections.Generic.IReadOnlyList<Schema.Shop.Author> all = await session.All();
                    var first = await session.Authors.First();
                    System.Guid? ofFirst = first?.Id;
                    _ = (whole, found, some, key, seen, name, all, ofFirst);
                }
            }
            """;

        await Assert.That(Messages(Driver(units))).IsEmpty();

        await Assert
            .That(
                GeneratedCodeCompilation.Errors(
                    $"{Schema}\n{units}",
                    "#nullable enable\nusing Schema.Shop;\n" + caller
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments(
        "from b in a.books where b.year == year select one { b.id; b.title }",
        "QResultLast?"
    )]
    [Arguments(
        "from b in a.books order by b.year descending take 1 select one { b.id; b.title }",
        "QResultLast?"
    )]
    [Arguments(
        "from b in a.books order by b.year take 1 select one b { id; title }",
        "QResultLast?"
    )]
    [Arguments("from b in Book where b.id == order select one { b.id; b.tags }", "QResultLast?")]
    [Arguments(
        "from b in Book where b.author.id == a.id && b.year == a.born select one b.id",
        "long?"
    )]
    [Arguments("from b in a.books order by b.year take 1 select one b.title", "string?")]
    [Arguments(
        "from b in a.books order by b.year take 1 select one b.tags",
        "IReadOnlySet<string>?"
    )]
    [Arguments("from b in a.books order by b.year take 1 select one b.author", "AuthorKey?")]
    [Arguments("from b in a.books order by b.year take 1 select one b.year * 2", "int?")]
    [Arguments(
        "from n in Note where n.line.order == order && n.line.number == a.born select one n.id",
        "long?"
    )]
    public async Task A_query_in_parentheses_gives_an_object_or_null(string query, string type)
    {
        var unit = (string body) => Query($"from a in Author select {{ a.id; last = ({body}) }}");
        var run = Driver(unit(query));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains(type + " Last)");

        await Assert
            .That(Sql(Code(run)))
            .IsEquivalentTo(
                Sql(Code(Driver(unit(query.Replace("one ", "", StringComparison.Ordinal)))))
            );

        await Assert
            .That(
                GeneratedCodeCompilation
                    .Errors($"{Schema}\n{unit(query)}", "")
                    .Select(x => x.ToString())
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("from b in a.books select one { b.id }", "rows of 'Book'")]
    [Arguments("from b in a.books where b.title == text select one b.id", "rows of 'Book'")]
    [Arguments("from b in a.books where b.year == b.edition select one b.id", "rows of 'Book'")]
    [Arguments("from b in a.books group b by b.year into g select one { g.year }", "groups")]
    [Arguments(
        "from e in (from b in Book select { b.id }) where e.id == order select one { e.id }",
        "rows"
    )]
    public async Task A_query_in_parentheses_that_may_give_several_is_refused(
        string query,
        string rows
    )
    {
        var unit = Query($"from a in Author select {{ a.id; last = ({query}) }}");
        var found = Found(Driver(unit));

        await Assert.That(found.Select(x => x.Id)).IsEquivalentTo(["ORM707"]);
        await Assert.That(Message(found[0])).StartsWith($"Query 'q' may give several {rows}, and");
        await Assert.That(Written(unit, found[0])).IsEqualTo("one");
    }

    [Test]
    public async Task An_optional_value_in_parentheses_cannot_say_whether_there_was_a_row()
    {
        var found = Found(
            Driver(
                Query(
                    "from a in Author select { a.id; slot = (from b in a.books order by b.year take 1 select one b.slot) }"
                )
            )
        );

        await Assert
            .That(found.Select(x => $"{x.Id} {Message(x)}"))
            .IsEquivalentTo([
                "ORM150 Query 'q': 'select one b.slot' of a value that may be missing could not tell it from a row that was not found; write 'select one { b.slot }'",
            ]);
    }

    private static string Query(string body) =>
        $$"""query q(id: Uuid, text: String, year: Int, order: Long, missing: String?, several: List<String>, author: Author) { {{body}} }""";

    private static string Kept(string rule) =>
        Schema.Replace("short_code {", "short_code @stored {").Replace("unique(short_code)", rule);

    private static GeneratorDriverRunResult Driver(string units) => DriverOver(Schema, units);

    private static GeneratorDriverRunResult DriverOver(string schema, string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", $"{schema}\n{units}"))
            .RunGenerators(CSharpCompilation.Create("Test"))
            .GetRunResult();

    private static IReadOnlyList<Diagnostic> Found(GeneratorDriverRunResult run) =>
        [.. run.Diagnostics.Where(x => x.Severity == DiagnosticSeverity.Error)];

    private static IReadOnlyList<string> Messages(GeneratorDriverRunResult run) =>
        [.. Found(run).Select(x => $"{x.Id} {Message(x)}")];

    private static string Message(Diagnostic diagnostic) =>
        diagnostic.GetMessage(CultureInfo.InvariantCulture);

    private static string Code(GeneratorDriverRunResult run) =>
        string.Join("\n", run.GeneratedTrees.Select(x => x.ToString()));

    private static string Written(string units, Diagnostic diagnostic)
    {
        var source = $"{Schema}\n{units}";
        var span = diagnostic.Location.SourceSpan;

        return source.Substring(span.Start, span.Length);
    }

    private static IReadOnlyList<string> Sql(string code) =>
        [.. code.Split('\n').Where(x => x.Contains("SELECT ", StringComparison.Ordinal))];
}
