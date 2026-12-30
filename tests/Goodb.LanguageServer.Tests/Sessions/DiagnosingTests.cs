using System.Diagnostics;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Sessions;

// Feature 039: what is published, and when.
public sealed class DiagnosingTests
{
    private static readonly TimeSpan TypingWithoutAnswer = TimeSpan.FromSeconds(20);

    [Test]
    public async Task Tells_code_severity_source_range_and_version()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        var found = await session.OpenDocument("shop.goql", Samples.Broken);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM002");

        await Assert
            .That(diagnostic["codeDescription"]!["href"]!.GetValue<string>())
            .IsEqualTo("https://danfma.github.io/goodb/diagnostics/ORM002");

        await Assert.That(diagnostic["severity"]!.GetValue<int>()).IsEqualTo(1);
        await Assert.That(diagnostic["source"]!.GetValue<string>()).IsEqualTo("goodbql");
        await Assert.That(diagnostic["message"]!.GetValue<string>()).Contains("'Strin'");
        await Assert.That(EditorSession.RangeOf(diagnostic)).IsEqualTo("4:8-4:13");
    }

    // Feature 043: an extension that two files declare with two schemas.
    [Test]
    public async Task Tells_of_an_extension_declared_with_two_schemas()
    {
        var project = new SampleProject();
        project.Save(
            "other.goql",
            "module other;\npostgres::extension unaccent @schema(\"ext\");\n"
        );
        await using var session = await EditorSession.Open(project);

        var found = await session.OpenDocument(
            "shop.goql",
            "module shop;\npostgres::extension unaccent;\n"
        );

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM387");
        await Assert.That(diagnostic["message"]!.GetValue<string>()).Contains("'ext'");
        await Assert.That(diagnostic["message"]!.GetValue<string>()).Contains("'public'");
    }

    // Feature 061: inside a condition written as a text.
    [Test]
    public async Task Says_where_an_error_is_inside_a_text_and_that_SQL_says_it_is_SQL()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        const string text =
            "module shop;\nentity A { id: Int @primary; name: String; rules { check(\"nam != \\\"x\\\"\", name: \"c\"); } }\n";

        var found = await session.OpenDocument("shop.goql", text);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM031");
        await Assert.That(EditorSession.RangeOf(diagnostic)).IsEqualTo("1:58-1:61");
    }

    [Test]
    public async Task Says_that_SQL_takes_its_language()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        const string text =
            "module shop;\nentity A { id: Int @primary; name: String; rules { check(\"length(name) == 1\", name: \"c\"); } }\n";

        var found = await session.OpenDocument("shop.goql", text);

        await Assert
            .That(found.Single()!["message"]!.GetValue<string>())
            .Contains("language: \"sql\"");
    }

    [Test]
    public async Task Says_where_an_into_that_builds_nothing_is_written()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        const string text =
            "module shop;\nentity A { id: Int @primary; }\nquery q() {\n  from a in A\n"
            + "  select { n = count(from b in A select b { id } into App.B) }\n}\n";

        var found = await session.OpenDocument("shop.goql", text);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM401");
        await Assert.That(EditorSession.RangeOf(diagnostic)).IsEqualTo("4:49-4:53");
    }

    [Test]
    public async Task Warns_of_a_mutation_that_may_stay_half_written()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        const string text =
            "module shop;\n"
            + "entity Order { id: Int @primary @generated; note: String; }\n"
            + "entity Line { id: Uuid @primary; order: Order; }\n"
            + "mutation place_order(note: String, line_id: Uuid) {\n"
            + "  with o = (insert Order x { x.note = note })\n"
            + "  insert Line l { l.id = line_id; l.order = o }\n"
            + "}\n";

        var found = await session.OpenDocument("shop.goql", text);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM585");
        await Assert.That(diagnostic["severity"]!.GetValue<int>()).IsEqualTo(2);
        await Assert.That(diagnostic["message"]!.GetValue<string>()).Contains("'insert Order x'");
        await Assert.That(EditorSession.RangeOf(diagnostic)).IsEqualTo("3:9-3:20");
    }

    [Test]
    public async Task Warns_of_a_multi_command_mutation_with_caller_keys_on_SQLite_alone()
    {
        var project = new SampleProject();

        project.Save(
            "Shop.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>"
                + "<PackageReference Include=\"Goodb.Provider.Sqlite\" />"
                + "</ItemGroup></Project>"
        );

        await using var session = await EditorSession.Open(project);

        const string text =
            "module shop;\n"
            + "entity Order { id: Uuid @primary; note: String; }\n"
            + "entity Line { id: Uuid @primary; order: Order; }\n"
            + "mutation place_order(order_id: Uuid, note: String, line_id: Uuid) {\n"
            + "  with o = (insert Order x { x.id = order_id; x.note = note })\n"
            + "  insert Line l { l.id = line_id; l.order = o }\n"
            + "}\n";

        var found = await session.OpenDocument("shop.goql", text);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM585");
        await Assert.That(diagnostic["severity"]!.GetValue<int>()).IsEqualTo(2);
        await Assert.That(diagnostic["message"]!.GetValue<string>()).Contains("SQLite");
    }

    [Test]
    public async Task Says_that_if_comes_before_the_else_update_block()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        const string text =
            "module shop;\n"
            + "entity Item { id: Int @primary; name: String; stock: Int; }\n"
            + "mutation m(id: Int, name: String, stock: Int) {\n"
            + "  insert Item i matched by i.id { i.id = id; i.name = name; i.stock = stock }\n"
            + "  else update { i.name = name } if i.stock < stock\n"
            + "}\n";

        var found = await session.OpenDocument("shop.goql", text);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM590");

        await Assert
            .That(diagnostic["message"]!.GetValue<string>())
            .IsEqualTo("Mutation 'm': 'if' comes before the '{ … }' block of 'else update'");

        await Assert.That(EditorSession.RangeOf(diagnostic)).IsEqualTo("4:32-4:34");
    }

    [Test]
    public async Task Says_what_to_write_when_a_shared_reference_is_compared_in_if()
    {
        await using var session = await EditorSession.Open(new SampleProject());

        const string text =
            "module shop;\n"
            + "entity Target { id: Int @primary; tenant: Int; rules { unique(tenant, id); } }\n"
            + "entity Slot {\n"
            + "  id: Int @primary;\n"
            + "  tenant: Int;\n"
            + "  ref: Target by (tenant shared, id);\n"
            + "  note: String; rules { unique(tenant, ref); }\n"
            + "}\n"
            + "record SlotRow { id: Int; tenant: Int; ref: Int; note: String; }\n"
            + "mutation sync(rows: List<SlotRow>) {\n"
            + "  insert Slot s from row in rows matched by s.id {\n"
            + "    s.id = row.id\n"
            + "    s.tenant = row.tenant\n"
            + "    s.ref.id = row.ref\n"
            + "    s.note = row.note\n"
            + "  } else update same if s.ref == row.ref\n"
            + "}\n";

        var found = await session.OpenDocument("shop.goql", text);

        var diagnostic = found.Single()!;
        await Assert.That(diagnostic["code"]!.GetValue<string>()).IsEqualTo("ORM634");

        await Assert
            .That(diagnostic["message"]!.GetValue<string>())
            .Contains("write 's.ref.id == row.ref'");

        await Assert.That(EditorSession.RangeOf(diagnostic)).IsEqualTo("15:30-15:32");
    }

    [Test]
    public async Task A_file_that_closes_leaves_what_the_disk_has()
    {
        var project = new SampleProject();
        project.Save("saved.goql", Samples.Broken);
        await using var session = await EditorSession.Open(project);
        await session.OpenDocument("shop.goql", "module shop; entity {");
        await session.Told();

        session.Close("shop.goql");

        await session.Says("shop.goql", string.Empty);

        await session.OpenDocument("saved.goql", Samples.Schema.Replace("Customer", "Buyer"));
        session.Close("saved.goql");

        await session.Says("saved.goql", "ORM002");
    }

    [Test]
    public async Task Judges_the_whole_project_with_one_file_open()
    {
        var project = new SampleProject();
        project.Save("schema/shop.goql", Samples.Schema);

        project.Save(
            "wrong.goql",
            Samples.Unit.Replace("customer_by_id", "other").Replace("c.name", "c.nam")
        );

        await using var session = await EditorSession.Open(project);

        var found = await session.OpenDocument("units.goql", Samples.Unit);

        await Assert.That(found.Count).IsEqualTo(0);
        await Assert.That((await session.Told())["wrong.goql"]).IsEqualTo("ORM011");
    }

    [Test]
    public async Task In_a_burst_of_changes_the_last_wins_and_nothing_older_follows_it()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        var large = Large(1500);
        await session.OpenDocument("shop.goql", large);
        var at = large.IndexOf("String", StringComparison.Ordinal);
        var burst = new List<byte>();

        // Versions 2 to 41, broken in the even ones, in one write.
        for (var version = 2; version <= 41; version++)
        {
            var length = version % 2 == 0 ? 6 : 5;
            var replacement = version % 2 == 0 ? "Strin" : "String";

            burst.AddRange(
                LanguageServerClient.Framed(
                    session.ChangeMessage(
                        "shop.goql",
                        session.Edit("shop.goql", at, length, replacement)
                    )
                )
            );
        }

        session.Client.SendRaw([.. burst]);

        var last = await session.DiagnosticsOf("shop.goql");
        var after = await session.Client.Drain(TimeSpan.FromSeconds(1));
        var versions = Versions(session);

        await Assert.That(last.Count).IsEqualTo(0);
        await Assert.That(after.Count).IsEqualTo(0);
        await Assert.That(versions).IsInOrder();
        await Assert.That(versions.Count).IsLessThan(10);
    }

    [Test]
    public async Task Typing_without_a_pause_is_answered_on_the_way()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        var large = Large(3000);
        await session.OpenDocument("shop.goql", large);
        var at = large.IndexOf("String", StringComparison.Ordinal);
        var onTheWay = 0;
        var typing = Stopwatch.StartNew();

        // Until there is an answer, not for a number of keys: how long a diagnosis takes depends on what else runs.
        for (var key = 0; onTheWay == 0 && typing.Elapsed < TypingWithoutAnswer; key++)
        {
            var isBroken = key % 2 == 0;

            session.SendChanges(
                "shop.goql",
                session.Edit("shop.goql", at, isBroken ? 6 : 5, isBroken ? "Strin" : "String")
            );

            onTheWay += (await session.Client.Drain(TimeSpan.FromMilliseconds(15))).Count;
        }

        // One more key: the answer to the last one may be among those taken.
        await session.Change("shop.goql", session.Edit("shop.goql", 0, 0, "\n"));

        await Assert.That(onTheWay).IsGreaterThan(0);
        await Assert.That(Versions(session)).IsInOrder();
    }

    [Test]
    public async Task Answers_while_it_diagnoses()
    {
        await using var session = await EditorSession.Open(new SampleProject());
        session.Send("shop.goql", Large(8000));
        await Task.Delay(100);

        await Assert.That(await session.Leave()).IsTrue();
    }

    private static List<int> Versions(EditorSession session) =>
        [
            .. session
                .Client.Taken.Where(x =>
                    x["method"]?.ToString() == LanguageServerClient.Diagnostics
                )
                .Select(x => x["params"]!["version"]!.GetValue<int>()),
        ];

    private static string Large(int entities) =>
        Samples.Schema
        + string.Concat(
            Enumerable
                .Range(0, entities)
                .Select(x => $"entity Thing{x} {{\n  id: Uuid @primary;\n  name: String;\n}}\n")
        );
}
