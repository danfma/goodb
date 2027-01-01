using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A <c>join</c> that follows a reference or a collection (120): what it is in SQL, and what is refused.</summary>
public sealed class JoinByPathTests
{
    private const string Schema = """
        module work

        entity Company { id: Int @primary; name: String; staff: Bag<Owner>(owner: company) }

        entity Owner {
            id: Int @primary
            name: String
            company: Company
            sponsor: Company?
            jobs: Bag<Job>(owner: owner)
            tags: Set<String>
        }

        entity Job {
            id: Int @primary
            title: String
            priority: Int
            owner: Owner
            backup: Owner?
            desk: Desk? by (room shared, number)
            room: Int
            lines: Bag<Line>
            labels: Map<String, String>(table: "job_labels")
        }

        entity Line { id: Int @primary; job: Job; quantity: Int; text: String }

        entity Desk {
            room: Int
            number: Int
            label: String
            rules { primary(room, number) }
        }

        entity Pair { id: Int @primary; first: Owner; second: Owner; same: Int }

        entity Person { id: Int @primary; name: String; manager: Person?; reports: Bag<Person> }

        external entity Badge { code: String @primary; text: String }

        entity Wearer { id: Int @primary; badge: Badge }
        """;

    private const string Relation = "\"j\".\"owner_id\" = \"o\".\"id\"";

    [Test]
    [Arguments(
        "from j in Job join o in j.owner select { j.id; o.name }",
        "INNER JOIN \"work\".\"owner\" \"o\" ON " + Relation
    )]
    [Arguments(
        "from j in Job join o in j.owner on o.name == text && j.priority > 1 select { j.id; o.name }",
        "INNER JOIN \"work\".\"owner\" \"o\" ON " + Relation + " AND \"o\".\"name\" = $1 AND"
    )]
    [Arguments(
        "from j in Job join o in j.owner on o.name == text || j.priority > 1 select { j.id; o.name }",
        "INNER JOIN \"work\".\"owner\" \"o\" ON " + Relation + " AND (\"o\".\"name\" = $1 OR"
    )]
    [Arguments(
        "from j in Job left join b in j.backup select { j.id; b?.name }",
        "LEFT JOIN \"work\".\"owner\" \"b\" ON \"j\".\"backup_id\" = \"b\".\"id\""
    )]
    [Arguments(
        "from j in Job join l in j.lines select { j.id; l.text }",
        "INNER JOIN \"work\".\"line\" \"l\" ON \"l\".\"job_id\" = \"j\".\"id\""
    )]
    [Arguments(
        "from j in Job left join l in j.lines on l.quantity > 1 select { j.id; l?.text }",
        "LEFT JOIN \"work\".\"line\" \"l\" ON \"l\".\"job_id\" = \"j\".\"id\" AND \"l\".\"quantity\" > $1"
    )]
    [Arguments(
        "from j in Job join d in j.desk select { j.id; d.label }",
        "INNER JOIN \"work\".\"desk\" \"d\" ON \"j\".\"room\" = \"d\".\"room\" AND \"j\".\"desk_number\" = \"d\".\"number\""
    )]
    [Arguments(
        "from w in Wearer join b in w.badge select { w.id; b.text }",
        "\"badge\" \"b\" ON \"w\".\"badge_id\" = \"b\".\"code\""
    )]
    public async Task The_relation_is_the_condition(string query, string join)
    {
        var run = Driver(Query(query));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains(join);
    }

    [Test]
    // The row that is joined is the one that the path reads: a member, a longer path, a shape, a collection.
    [Arguments("from j in Job join o in j.owner select { o.name; again = j.owner.name }", "INNER")]
    [Arguments(
        "from j in Job join o in j.owner where j.owner.name == text order by j.owner.name select { o.id }",
        "INNER"
    )]
    [Arguments("from j in Job join o in j.owner select j { id; owner: { name } }", "INNER")]
    [Arguments(
        "from j in Job join o in j.owner select { j.id; n = count(from x in j.owner.jobs select x.id) }",
        "INNER"
    )]
    [Arguments(
        "from j in Job join c in j.owner.company select { c.name; again = j.owner.company.name; own = j.owner.name }",
        "INNER INNER"
    )]
    [Arguments(
        "from j in Job join o in j.owner join c in o.company select { c.name; again = j.owner.company.name; z = o.sponsor.name }",
        "INNER INNER LEFT"
    )]
    [Arguments(
        "from j in Job join o in j.owner on j.priority > 1 select { o.name; again = j.owner.name }",
        "INNER"
    )]
    [Arguments(
        "from j in Job join b in j.backup select { b.name; again = j.backup.name }",
        "INNER"
    )]
    [Arguments(
        "from j in Job left join b in j.backup select { b?.name; again = j.backup.name }",
        "LEFT"
    )]
    [Arguments("from j in Job left join b in j.backup select j { id; backup: { name } }", "LEFT")]
    // Where the two may differ, each is joined.
    [Arguments(
        "from j in Job left join o in j.owner select { o?.name; again = j.owner.name }",
        "LEFT INNER"
    )]
    [Arguments(
        "from j in Job left join b in j.backup on b.name == text select { b?.name; again = j.backup.name }",
        "LEFT LEFT"
    )]
    [Arguments(
        "from j in Job join a in j.owner join b in j.backup select { a.name; z = b.name; x = j.owner.name; y = j.backup.name }",
        "INNER INNER"
    )]
    // After an optional reference a path may lead to no row, whatever was joined, and what it goes through is no reason to lose one.
    [Arguments(
        "from j in Job join b in j.backup select { j.id; x = j.backup.company.name }",
        "INNER LEFT"
    )]
    [Arguments(
        "from j in Job join b in j.backup select { j.id; x = b.company.name }",
        "INNER INNER"
    )]
    [Arguments(
        "from j in Job join b in j.backup select { x = j.backup.company.name; y = b.company.name }",
        "INNER LEFT INNER"
    )]
    [Arguments(
        "from j in Job join b in j.backup select { y = b.company.name; x = j.backup.company.name }",
        "INNER INNER LEFT"
    )]
    [Arguments(
        "from j in Job left join b in j.backup select { x = j.backup.company.name; y = b?.company.name }",
        "LEFT LEFT"
    )]
    [Arguments(
        "from j in Job join b in j.backup select j { id; backup: { name; company: { name } } }",
        "INNER LEFT"
    )]
    [Arguments(
        "from j in Job join b in j.backup select { j.id; n = count(from x in j.backup.company.staff select x.id) }",
        "INNER LEFT"
    )]
    [Arguments(
        "from j in Job join b in j.backup left join c in j.backup.company select { c?.name; x = j.backup.company.name }",
        "INNER LEFT"
    )]
    [Arguments(
        "from j in Job join b in j.backup left join c in j.backup.company select { c?.name; x = b.company.name }",
        "INNER LEFT INNER"
    )]
    [Arguments(
        "from j in Job join b in j.backup left join c in b.company select { c?.name; x = b.company.name }",
        "INNER LEFT INNER"
    )]
    [Arguments(
        "from j in Job join b in j.backup join c in j.backup.company select { c.name; x = j.backup.company.name; y = b.company.name }",
        "INNER INNER"
    )]
    [Arguments(
        "from p in Person join m in p.manager select { x = p.manager.manager.manager.name; y = m.manager.name }",
        "INNER LEFT LEFT"
    )]
    // What was read before the 'join', and what a group reads of its rows, have a JOIN of their own.
    [Arguments(
        "from j in Job where j.owner.name == text join o in j.owner select { o.name; again = j.owner.name }",
        "INNER INNER"
    )]
    [Arguments(
        "from j in Job join o in j.owner group j by o.name into g select { g.name; n = max(from x in g select x.owner.name) }",
        "INNER INNER"
    )]
    public async Task One_row_is_joined_once(string query, string joins)
    {
        var run = Driver(Query(query));

        await Assert.That(Messages(run)).IsEmpty();

        var statements = Sql(Code(run));

        await Assert.That(statements.Count).IsEqualTo(2);

        foreach (var sql in statements)
        {
            await Assert.That(Joins(sql)).IsEqualTo(joins);
        }

        await Assert
            .That(GeneratedCodeCompilation.Errors($"{Schema}\n{Query(query)}", ""))
            .IsEmpty();
    }

    [Test]
    public async Task The_name_of_the_row_may_be_that_of_the_reference()
    {
        var run = Driver(
            Query(
                "from j in Job left join owner in j.owner select { owner?.name; x = j.owner.name }"
            )
        );

        await Assert.That(Messages(run)).IsEmpty();

        await Assert
            .That(Code(run))
            .Contains("\"owner\" \"owner#2\" ON")
            .And.Contains("\"owner\" \"owner\" ON");
    }

    [Test]
    [Arguments("from j in Job join b in j.backup select { b.name }", "string Name")]
    [Arguments("from j in Job left join b in j.backup select { b?.name }", "string? Name")]
    [Arguments("from j in Job left join o in j.owner select { o?.name }", "string? Name")]
    [Arguments("from j in Job join b in j.backup select { x = j.backup.name }", "string? X")]
    [Arguments("from j in Job left join o in j.owner select { x = j.owner.name }", "string X")]
    public async Task A_member_is_optional_as_its_path_says(string query, string member)
    {
        var run = Driver(Query(query));

        await Assert.That(Messages(run)).IsEmpty();
        await Assert.That(Code(run)).Contains($"QResult({member})");
    }

    [Test]
    [Arguments("from j in Job join o in j.owner where j.id == id select one { j.id; o.name }")]
    [Arguments("from j in Job left join b in j.backup where j.id == id select one { b?.name }")]
    [Arguments("from j in Job join c in j.owner.company where j.id == id select one { c.name }")]
    [Arguments("from j in Job join d in j.desk where j.id == id select one { d.label }")]
    public async Task A_reference_meets_one_row_at_most(string query) =>
        await Assert.That(Messages(Driver(Query(query)))).IsEmpty();

    [Test]
    public async Task A_collection_may_meet_several_rows()
    {
        var found = Messages(
            Driver(Query("from j in Job join l in j.lines where j.id == id select one { l.text }"))
        );

        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(found[0]).StartsWith("ORM707").And.Contains("'Line'");
    }

    [Test]
    [Arguments(
        "from j in Job join o in j.owner group j by o.name into g select { g.name; n = count(g) }"
    )]
    [Arguments(
        "from j in Job join o in j.owner group o by j.owner.name into g select { g.name; n = max(from x in g select x.company.name) }"
    )]
    [Arguments(
        "from j in Job join l in j.lines order by l.quantity pick 1 per j.id select { j.id; l.text; x = j.owner.name }"
    )]
    [Arguments(
        "from j in Job join o in j.owner order by j.id take 2 where o.name == text select { j.owner.name }"
    )]
    [Arguments(
        "from j in Job order by j.id take 2 join o in j.owner select { o.name; x = j.owner.company.name }"
    )]
    [Arguments("from j in Job join o in j.owner select distinct { o.name } into Names")]
    [Arguments(
        "from j in Job join o in j.owner order by j.owner.id select distinct { o.id; o.name }"
    )]
    [Arguments(
        "from e in (from j in Job join o in j.owner select { o.name }) also (from p in Person join m in p.manager select { m.name }) select e"
    )]
    [Arguments(
        "from j in Job select { j.id; xs = (from l in j.lines join o in j.owner select { l.id; o.name; x = j.owner.name }) }"
    )]
    [Arguments(
        "from j in Job where any(from l in Line join k in l.job join o in k.owner where o.id == j.id) select j"
    )]
    [Arguments(
        "from o in Owner left join j in o.jobs left join l in j.lines left join b in j.backup select { o.id; l?.text; b?.name }"
    )]
    [Arguments("from j in Job join o in j.owner lock o to update select { j.id; o.name }")]
    [Arguments(
        "from j in Job join o in j.owner lock j.owner to keep lock o.company to keep select { j.id; o.name }"
    )]
    [Arguments("from j in Job join b in j.backup lock b.company to keep select { j.id; b.name }")]
    [Arguments("from o in Owner join j in o.jobs lock j to update select { j.id; o.name }")]
    [Arguments(
        "from p in Person join r in p.reports join m in p.manager select { r.name; boss = m.name }"
    )]
    public async Task It_goes_with_every_other_clause(string query)
    {
        var unit = Query(query);

        await Assert.That(Messages(Driver(unit))).IsEmpty();

        await Assert
            .That(
                GeneratedCodeCompilation.Errors(
                    $"{Schema}\n{unit}",
                    "public readonly record struct Names(string Name);"
                )
            )
            .IsEmpty();
    }

    [Test]
    [Arguments("let t = text from j in Job join o in t.owner select j", "ORM140", "t")]
    [Arguments("from j in Job let o2 = j.owner; join o in o2.company select j", "ORM140", "o2")]
    [Arguments("from j in Job join o in id.owner select j", "ORM140", "id")]
    [Arguments(
        "from j in Job join o in k.owner join k in Job on k.id == j.id select j",
        "ORM140",
        "k"
    )]
    [Arguments(
        "from j in Job left join b in j.backup join c in b?.company select j",
        "ORM140",
        "company"
    )]
    [Arguments("from o in Owner join t in o.tags select o", "ORM140", "tags")]
    [Arguments("from j in Job join t in j.labels select j", "ORM140", "labels")]
    [Arguments("from o in Owner join t in o.jobs.lines select o", "ORM140", "jobs")]
    [Arguments("from j in Job join t in j.title select j", "ORM140", "title")]
    [Arguments("from j in Job join t in j.nothing select j", "ORM011", "nothing")]
    [Arguments("from j in Job join t in j.owner.nothing select j", "ORM011", "nothing")]
    public async Task What_is_no_relation_is_refused(string query, string id, string place)
    {
        var unit = Query(query);
        var found = Found(Driver(unit));

        await Assert.That(found.Select(x => x.Id)).IsEquivalentTo([id]);
        await Assert.That(Written(unit, found[0])).IsEqualTo(place);
    }

    [Test]
    [Arguments("join o in Owner on o.id == j.owner.id", "join o in j.owner")]
    [Arguments("join o in Owner on j.owner.id == o.id", "join o in j.owner")]
    [Arguments("join o in Owner on (j.owner.id == o.id)", "join o in j.owner")]
    [Arguments("left join b in Owner on b.id == j.backup.id", "left join b in j.backup")]
    [Arguments(
        "join o in Owner on o.id == j.owner.id && o.name == text",
        "join o in j.owner on o.name == text"
    )]
    [Arguments(
        "join o in Owner on o.name == text && o.id == j.owner.id && (j.id > 1 || j.id < 0)",
        "join o in j.owner on o.name == text && (j.id > 1 || j.id < 0)"
    )]
    [Arguments("join c in Company on c.id == j.owner.company.id", "join c in j.owner.company")]
    [Arguments("join l in Line on l.job.id == j.id", "join l in j.lines")]
    [Arguments(
        "left join l in Line on j.id == l.job.id && l.quantity > 1",
        "left join l in j.lines on l.quantity > 1"
    )]
    [Arguments(
        "join d in Desk on d.room == j.room && d.number == j.desk.number",
        "join d in j.desk"
    )]
    [Arguments(
        "left join b in Owner on b.id == j.backup.id join c in Company on c.id == b?.company.id",
        "left join b in j.backup"
    )]
    public async Task A_condition_that_says_a_relation_again_is_refused(string joins, string path)
    {
        var unit = Query($"from j in Job {joins} select {{ j.id }}");
        var found = Found(Driver(unit));

        await Assert.That(found.All(x => x.Id == "ORM711")).IsTrue();
        await Assert.That(Message(found[0])).Contains($"write '{path}'");

        var corrected = found.Aggregate(
            unit,
            (text, x) => text.Replace(ClauseOf(unit, x), SuggestedBy(x), StringComparison.Ordinal)
        );

        await Assert.That(Messages(Driver(corrected))).IsEmpty();
    }

    [Test]
    [Arguments(
        "from p in Pair join o in Owner on o.id == p.first.id && o.id == p.second.id select p"
    )]
    [Arguments("from j in Job join o in Owner on o.id == j.owner.id || j.id == 1 select j")]
    [Arguments("from j in Job join o in Owner on o.id == j.priority select j")]
    [Arguments("from j in Job join d in Desk on d.number == j.desk.number select j")]
    [Arguments("from j in Job join o in Owner on o.id > j.owner.id select j")]
    [Arguments("from o in Owner join p in Pair on p.first.id == o.id select o")]
    [Arguments("from l in Line join m in Line on m.job.id == l.job.id select l")]
    public async Task A_condition_that_no_one_path_says_is_taken(string query) =>
        await Assert.That(Messages(Driver(Query(query)))).IsEmpty();

    [Test]
    public async Task The_error_is_at_the_condition()
    {
        var unit = Query("from j in Job join o in Owner on o.id == j.owner.id select j");
        var found = Found(Driver(unit));

        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(Written(unit, found[0])).IsEqualTo("o.id == j.owner.id");
    }

    // The kind of each JOIN, in the order of the statement.
    private static string Joins(string sql) =>
        string.Join(" ", Regex.Matches(sql, "(INNER|LEFT) JOIN \"").Select(x => x.Groups[1].Value));

    private static string Query(string body) => $$"""query q(id: Int, text: String) { {{body}} }""";

    private static GeneratorDriverRunResult Driver(string units) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/work.goql", $"{Schema}\n{units}"))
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

    private static string SuggestedBy(Diagnostic repeated) => Message(repeated).Split('\'')[^2];

    // The whole 'join' of the condition that the error is at, which begins as what the message says to write.
    private static string ClauseOf(string units, Diagnostic repeated)
    {
        var suggested = SuggestedBy(repeated);
        var beginning = suggested[..(suggested.IndexOf(" in ", StringComparison.Ordinal) + 4)];
        var source = $"{Schema}\n{units}";

        var start = source.LastIndexOf(
            beginning,
            repeated.Location.SourceSpan.Start,
            StringComparison.Ordinal
        );

        return source[start..repeated.Location.SourceSpan.End];
    }

    private static IReadOnlyList<string> Sql(string code) =>
        [.. code.Split('\n').Where(x => x.Contains(" JOIN ", StringComparison.Ordinal))];
}
