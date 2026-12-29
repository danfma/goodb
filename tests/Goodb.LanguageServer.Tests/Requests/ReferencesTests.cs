using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039: where what is named is named, in the project and in the file, and what a file declares.
public sealed class ReferencesTests
{
    private const string References = "textDocument/references";
    private const string Highlight = "textDocument/documentHighlight";
    private const string Symbols = "textDocument/documentSymbol";

    [Test]
    [Arguments("referencesProvider")]
    [Arguments("documentHighlightProvider")]
    [Arguments("documentSymbolProvider")]
    public async Task The_capability_is_announced(string capability)
    {
        await using var session = await Open();

        await Assert.That(session.Capabilities[capability]!.GetValue<bool>()).IsTrue();
    }

    [Test]
    public async Task References_are_found_in_files_that_are_not_open()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var found = await Asked(session, "title ==", includeDeclaration: true);

        await Assert
            .That(found)
            .IsEqualTo("schema.goql 10:2-10:7, units.goql 5:10-5:15, units.goql 6:19-6:24");
    }

    [Test]
    public async Task The_declaration_is_left_out_when_it_is_not_asked_for()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var found = await Asked(session, "title ==", includeDeclaration: false);

        await Assert.That(found).IsEqualTo("units.goql 5:10-5:15, units.goql 6:19-6:24");
    }

    [Test]
    public async Task A_name_that_no_file_declares_has_no_references()
    {
        await using var session = await Open();
        session.Send("units.goql", AskedDocuments.Units);

        var found = await Asked(session, "String", includeDeclaration: true);

        await Assert.That(found).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task The_highlights_of_a_file_tell_read_from_write()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", AskedDocuments.Units);

        var answer = await session.At(Highlight, "units.goql", "next = ");

        await Assert
            .That(
                string.Join(
                    ", ",
                    answer["result"]!
                        .AsArray()
                        .Select(x => $"{EditorSession.RangeOf(x!)} {x!["kind"]}")
                )
            )
            .IsEqualTo("4:6-4:10 3, 6:11-6:15 2");
    }

    [Test]
    public async Task The_symbols_of_a_file_nest()
    {
        await using var session = await Open();
        session.Send("schema.goql", AskedDocuments.Schema);

        var answer = await session.Client.Request(
            Symbols,
            new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = session.Project.UriOf("schema.goql"),
                },
            }
        );

        var user = answer["result"]!.AsArray()[1]!;

        await Assert
            .That(Told(answer["result"]!.AsArray()))
            .IsEqualTo("shop 2, User 5 (id 8, name 8), Book 5 (id 8, title 8, owner 8)");

        await Assert.That(EditorSession.RangeOf(user)).IsEqualTo("3:0-6:1");

        await Assert
            .That(
                EditorSession.RangeOf(
                    new JsonObject { ["range"] = user["selectionRange"]!.DeepClone() }
                )
            )
            .IsEqualTo("3:7-3:11");
    }

    [Test]
    public async Task A_query_without_from_and_its_results_appear_in_references_highlights_and_symbols()
    {
        const string rowless = """
            module shop;

            query book_page(label: String?) {
              let fallback = label ?? "none"
              select {
                items = (from b in Book order by b.id select b { id, title }),
                total = count(from b in Book),
                fallback
              }
            }
            """;

        await using var session = await Open();
        session.Project.Save("schema.goql", AskedDocuments.Schema);
        session.Send("units.goql", rowless);

        var references = await Asked(session, "title }", includeDeclaration: true);

        await Assert.That(references).IsEqualTo("schema.goql 10:2-10:7, units.goql 5:57-5:62");

        var highlight = await session.At(Highlight, "units.goql", "fallback = ");

        await Assert
            .That(
                string.Join(
                    ", ",
                    highlight["result"]!
                        .AsArray()
                        .Select(x => $"{EditorSession.RangeOf(x!)} {x!["kind"]}")
                )
            )
            .IsEqualTo("3:6-3:14 3, 7:4-7:12 2");

        var symbols = await session.Client.Request(
            Symbols,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf("units.goql") },
            }
        );

        await Assert.That(Told(symbols["result"]!.AsArray())).IsEqualTo("shop 2, book_page 6");
    }

    [Test]
    public async Task Atomic_bindings_key_parts_and_PostgreSQL_alone_statements_appear_in_references_highlights_and_symbols()
    {
        const string schema = """
            module billing;

            entity Enrollment {
              tenant_id: Int;
              id: Int;

              rules {
                primary(tenant_id, id);
              }
            }

            entity Sheet {
              tenant_id: Int;
              enrollment: Enrollment by (tenant_id shared, id);
              day: Int;
              prefix: String;
              code: String;
              price: Decimal? @check((price ?? 0) * 2 <= 100, name: "doubled");

              rules {
                primary(tenant_id, enrollment.id);
                unique(tenant_id, enrollment.id, day);
                check(prefix + "-" + code != "", name: "composed");
                unique(day, where: (price ?? 0) >= 0, name: "active_day");
              }
            }
            """;

        const string units = """
            module billing;

            mutation record_sheet(tenant_id: Int, enrollment: Enrollment, day: Int, price: Decimal?) {
              with saved = atomic(mode: "checkpoint") {
                with first = (
                  insert Sheet s matched by s.tenant_id, s.enrollment.id, s.day { s.tenant_id = tenant_id s.enrollment = enrollment s.day = day s.prefix = "a" s.code = "b" s.price = price }
                  else update { s.price ??= price }
                  returning s.day
                )
                update Sheet s where s.day == first set { s.price ??= price }
                returning s.day
              }
              update Sheet s where s.day == saved set { s.price ??= price }
            }
            """;

        var project = new SampleProject();

        project.Save(
            "Shop.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <GoodbDatabase>PostgreSql</GoodbDatabase>
              </PropertyGroup>
            </Project>
            """
        );

        await using var session = await EditorSession.Open(project);
        session.Project.Save("schema.goql", schema);
        session.Send("units.goql", units);

        // 'atomic' keyword has no references.
        await Assert
            .That(await Asked(session, "atomic(mode:", includeDeclaration: true))
            .IsEqualTo(string.Empty);

        // 'saved' binding highlights Write at declaration and Read after the atomic block.
        var savedHighlight = await session.At(Highlight, "units.goql", "saved = atomic");

        await Assert
            .That(
                string.Join(
                    ", ",
                    savedHighlight["result"]!
                        .AsArray()
                        .Select(x => $"{EditorSession.RangeOf(x!)} {x!["kind"]}")
                )
            )
            .IsEqualTo("3:7-3:12 3, 12:32-12:37 2");

        // 'reference.part' (enrollment.id) finds Enrollment.id across @primary, @unique and on conflict.
        var partRefs = await Asked(session, "enrollment.id, s.day", includeDeclaration: true);

        await Assert
            .That(partRefs)
            .IsEqualTo(
                "schema.goql 13:2-13:12, schema.goql 20:23-20:33, schema.goql 21:22-21:32, "
                    + "units.goql 5:47-5:57, units.goql 5:96-5:106"
            );

        var idPosition = units.IndexOf(".id, s.day", StringComparison.Ordinal) + 1;

        var idAnswer = await session.Client.Request(
            References,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf("units.goql") },
                ["position"] = session.PositionOf(units, idPosition),
                ["context"] = new JsonObject { ["includeDeclaration"] = true },
            }
        );

        var idRefs = string.Join(
            ", ",
            idAnswer["result"]!
                .AsArray()
                .Select(x =>
                    $"{Path.GetFileName(new Uri(x!["uri"]!.GetValue<string>()).LocalPath)} "
                    + EditorSession.RangeOf(x)
                )
        );

        await Assert
            .That(idRefs)
            .IsEqualTo(
                "schema.goql 4:2-4:4, schema.goql 7:23-7:25, schema.goql 13:47-13:49, "
                    + "schema.goql 20:34-20:36, schema.goql 21:33-21:35, units.goql 5:58-5:60"
            );

        var symbols = await session.Client.Request(
            Symbols,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf("units.goql") },
            }
        );

        await Assert
            .That(Told(symbols["result"]!.AsArray()))
            .IsEqualTo("billing 2, record_sheet 6");
    }

    private static string Told(JsonArray symbols) =>
        string.Join(
            ", ",
            symbols.Select(x =>
                $"{x!["name"]} {x["kind"]}"
                + (
                    x["children"]!.AsArray().Count == 0
                        ? string.Empty
                        : $" ({Told(x["children"]!.AsArray())})"
                )
            )
        );

    private static async Task<string> Asked(
        EditorSession session,
        string marker,
        bool includeDeclaration
    )
    {
        var text = session.TextOf("units.goql");

        var answer = await session.Client.Request(
            References,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf("units.goql") },
                ["position"] = session.PositionOf(
                    text,
                    text.IndexOf(marker, StringComparison.Ordinal)
                ),
                ["context"] = new JsonObject { ["includeDeclaration"] = includeDeclaration },
            }
        );

        return string.Join(
            ", ",
            answer["result"]!
                .AsArray()
                .Select(x =>
                    $"{Path.GetFileName(new Uri(x!["uri"]!.GetValue<string>()).LocalPath)} "
                    + EditorSession.RangeOf(x)
                )
        );
    }

    private static Task<EditorSession> Open() => EditorSession.Open(new SampleProject());
}
