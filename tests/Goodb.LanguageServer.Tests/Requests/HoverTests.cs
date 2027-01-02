using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039, third slice: what there is to show of the name under the cursor.
public sealed class HoverTests
{
    private const string Hover = "textDocument/hover";

    [Test]
    public async Task The_capability_is_announced()
    {
        await using var session = await Open();

        await Assert.That(session.Capabilities["hoverProvider"]!.GetValue<bool>()).IsTrue();
    }

    [Test]
    public async Task A_member_is_shown_in_markdown_with_its_column()
    {
        await using var session = await Open("markdown", "plaintext");

        var (kind, value, range) = await Shown(session, "name\n");

        await Assert.That(kind).IsEqualTo("markdown");

        await Assert
            .That(value)
            .IsEqualTo(
                """
                ```goodbql
                name: String @column("full`name")
                ```

                member

                Column ``full`name`` of `shop.user`
                """
            );

        await Assert.That(range).IsEqualTo("4:21-4:25");
    }

    [Test]
    public async Task The_columns_of_a_composite_reference_are_told_together()
    {
        await using var session = await Open("markdown");

        session.Send(
            "schema.goql",
            """
            module shop

            entity Seat { row: Int; column: Int; rules { primary(row, column) } }

            entity Ticket { id: Int @primary; seat: Seat }

            """
        );

        var answer = await session.At(Hover, "schema.goql", "seat: Seat");

        await Assert
            .That(answer["result"]!["contents"]!["value"]!.GetValue<string>())
            .EndsWith("Columns `seat_row`, `seat_column` of `shop.ticket`");
    }

    [Test]
    public async Task The_comment_above_a_declaration_is_text_and_not_markdown()
    {
        await using var session = await Open("markdown");

        var (_, value, _) = await Shown(session, "owner.name");

        await Assert.That(value).Contains("member");
        (_, value, _) = await Shown(session, "Book");
        await Assert.That(value).DoesNotContain("Who buys");

        session.Send("schema.goql", AskedDocuments.Schema);
        var answer = await session.At(Hover, "schema.goql", "User {");

        await Assert
            .That(answer["result"]!["contents"]!["value"]!.GetValue<string>())
            .Contains(@"Who buys \*books\*\.");
    }

    [Test]
    public async Task A_client_that_takes_no_markdown_is_shown_plain_text()
    {
        await using var session = await Open("plaintext");

        var (kind, value, _) = await Shown(session, "next; ");

        await Assert.That(kind).IsEqualTo("plaintext");

        await Assert
            .That(value)
            .IsEqualTo("let next = b.owner.name\n\nvalue of a let\n\nType: String");
    }

    [Test]
    public async Task A_unit_is_shown_with_its_signature_in_csharp()
    {
        await using var session = await Open("markdown");

        var (_, value, _) = await Shown(session, "titles");

        await Assert.That(value).StartsWith("```goodbql\nquery titles(wanted: String)\n```");
        await Assert.That(value).Contains("```csharp\npublic ");
        await Assert.That(value).Contains(" Titles(string wanted, ");
    }

    // 127: a value alone has no record around it, and what a 'returning' computes is shown as it is read.
    [Test]
    [Arguments(
        "query all_codes() { from i in Item select i.code }",
        "all_codes",
        "IReadOnlyList<string>> AllCodes("
    )]
    [Arguments(
        "query all_notes() { from i in Item select i.note }",
        "all_notes",
        "IReadOnlyList<string?>> AllNotes("
    )]
    [Arguments(
        "mutation twice() { update Item i where i.id == 1 set { i.id = 2 } returning one i.id * 2 }",
        "twice",
        "ValueTask<int?> Twice("
    )]
    public async Task A_value_alone_is_shown_as_what_the_unit_gives(
        string unit,
        string name,
        string signature
    )
    {
        await using var session = await Open("plaintext");

        session.Send(
            "units.goql",
            "module shop\nentity Item { id: Int @primary; code: String; note: String? }\n"
                + unit
                + "\n"
        );

        var (_, hover, _) = await Shown(session, name + "(");

        await Assert.That(hover).Contains(signature);
    }

    [Test]
    public async Task A_function_of_the_database_and_its_module_are_shown()
    {
        await using var session = await Open("plaintext");

        session.Send(
            "units.goql",
            "module shop\nfunction folded(value: String): String = \"lower\"\n"
                + "query fold(text: String) { select shop.folded(text) }\n"
        );

        var (_, function, _) = await Shown(session, "folded(text)");
        var (_, module, _) = await Shown(session, "shop.");

        await Assert
            .That(function)
            .IsEqualTo(
                "function folded(value: String): String = \"lower\"\n\nfunction of the database"
            );

        await Assert.That(module).IsEqualTo("module shop\n\nmodule");
    }

    [Test]
    public async Task A_function_that_gives_nothing_is_shown_as_it_is_declared()
    {
        await using var session = await Open("plaintext");

        session.Send(
            "units.goql",
            "module shop\nfunction note(text: String) = \"note\"\n"
                + "mutation write(text: String) { shop.note(text) }\n"
        );

        var (_, function, _) = await Shown(session, "note(text) }");

        await Assert
            .That(function)
            .IsEqualTo("function note(text: String) = \"note\"\n\nfunction of the database");
    }

    [Test]
    public async Task A_function_shows_the_column_types_of_its_parameters_and_result()
    {
        await using var session = await Open("plaintext");
        const string range = "@postgres::column_type(\"daterange\")";

        session.Send(
            "units.goql",
            $"module shop\nfunction whole(period: String {range}): String {range} = \"hull\";\n"
                + "query fold(text: String) { select shop::whole(text) }\n"
        );

        var (_, function, _) = await Shown(session, "whole(text)");
        var (_, parameter, _) = await Shown(session, "period");

        await Assert
            .That(function)
            .IsEqualTo(
                $"function whole(period: String {range}): String {range} = \"hull\";\n\nfunction of the database"
            );

        await Assert.That(parameter).StartsWith($"period: String {range}\n\nparameter");
    }

    [Test]
    public async Task Where_there_is_nothing_to_show_the_answer_is_null()
    {
        await using var session = await Open("markdown");

        var answer = await session.At(Hover, "units.goql", "select");

        await Assert.That(answer.ContainsKey("result")).IsTrue();
        await Assert.That(answer["result"]).IsNull();
    }

    [Test]
    public async Task Hover_works_in_matched_by_except_if_update_else_insert_and_for_contextual_keywords()
    {
        await using var session = await Open("markdown");

        session.Send(
            "matched.goql",
            """
            module matched

            entity Entry {
              id: Int @primary
              matched: String @unique
              same: String
              except: String
              keep: Int
              discard: Int
            }

            mutation save_entry(
              id: Int,
              matched: String,
              same: String,
              except: String,
              keep: Int,
              discard: Int
            ) {
              insert Entry e matched by e.matched {
                e.id = id
                e.matched = matched
                e.same = same
                e.except = except
                e.keep = keep
                e.discard = discard
              } else update same except e.except if e.keep <= keep
                else keep
              returning e
            }

            mutation touch_entry(id: Int, matched: String, same: String, except: String, keep: Int, discard: Int) {
              update Entry e matched by e.matched == matched {
                e.same = same
                e.keep = keep
                e.discard = discard
              } else insert same {
                e.id = id
                e.except = except
              }
              returning e
            }

            """
        );

        var matchedKey = (await session.At(Hover, "matched.goql", "matched {"))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var exceptedMember = (await session.At(Hover, "matched.goql", "except if"))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var ifMember = (await session.At(Hover, "matched.goql", "keep <="))["result"]!["contents"]![
            "value"
        ]!.GetValue<string>();

        var ifParam = (await session.At(Hover, "matched.goql", "keep\n    else"))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var updateKeyMember = (await session.At(Hover, "matched.goql", "matched =="))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var updateKeyParam = (await session.At(Hover, "matched.goql", "matched {\n    e.same"))[
            "result"
        ]!["contents"]!["value"]!.GetValue<string>();

        await Assert.That(matchedKey).Contains("Column `matched` of `matched.entry`");
        await Assert.That(exceptedMember).Contains("Column `except` of `matched.entry`");
        await Assert.That(ifMember).Contains("Column `keep` of `matched.entry`");
        await Assert.That(ifParam).Contains("parameter");
        await Assert.That(updateKeyMember).Contains("Column `matched` of `matched.entry`");
        await Assert.That(updateKeyParam).Contains("parameter");
    }

    [Test]
    public async Task Hover_shows_when_deleted_action_on_reference_member_and_on_annotation()
    {
        await using var session = await Open("markdown");

        session.Send(
            "when_deleted.goql",
            """
            module deals

            entity Account { id: Int @primary }
            entity Lead { id: Int @primary }

            entity Contract {
                id: Int @primary
                account: Account @when_deleted(delete)
                lead: Lead? @when_deleted(null)
            }

            """
        );

        var accountHover = (await session.At(Hover, "when_deleted.goql", "account: Account"))[
            "result"
        ]!["contents"]!["value"]!.GetValue<string>();

        var leadHover = (await session.At(Hover, "when_deleted.goql", "lead: Lead"))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var annotationHover = (
            await session.At(Hover, "when_deleted.goql", "when_deleted(delete)")
        )["result"]!["contents"]!["value"]!.GetValue<string>();

        await Assert
            .That(accountHover)
            .Contains("Column `account_id` of `deals.contract` (`ON DELETE CASCADE`)");

        await Assert
            .That(leadHover)
            .Contains("Column `lead_id` of `deals.contract` (`ON DELETE SET NULL`)");

        await Assert.That(annotationHover).Contains("ON DELETE CASCADE");
        await Assert.That(annotationHover).Contains("ON DELETE SET NULL");
    }

    [Test]
    [Arguments("lower(", "lower(text: String): String")]
    [Arguments("has_key(", "has_key(map: Map, key): Bool")]
    [Arguments("minutes(", "minutes(count: Int | Short): Duration")]
    [Arguments("now()", "now(): DateTime")]
    public async Task A_function_of_the_language_shows_what_it_takes_and_gives(
        string marker,
        string signature
    )
    {
        await using var session = await Open("markdown");

        session.Send(
            "units.goql",
            """
            module shop

            entity Stay { id: Int @primary; name: String; at: DateTime @default(now()); words: Map<String, String> }

            query stays(name: String) {
              from s in Stay
              where lower(s.name) == name && has_key(s.words, "a") && s.at + minutes(5) < now()
              select s
            }
            """
        );

        var (_, hover, _) = await Shown(session, marker);

        await Assert.That(hover).Contains(signature);
    }

    [Test]
    public async Task Aggregate_functions_show_their_signature_kind_and_description_on_hover()
    {
        await using var session = await Open("markdown");

        session.Send(
            "units.goql",
            """
            module shop

            query summary() {
              from u in User
              where any(from b in Book where b.owner.id == u.id)
              select {
                total = count(from b in Book where b.owner.id == u.id)
                ok = all(from b in Book where b.owner.id == u.id select b.title != "")
                letters = sum(from b in Book where b.owner.id == u.id select length(b.title))
                mean = average(from b in Book where b.owner.id == u.id select length(b.title))
                first = min(from b in Book where b.owner.id == u.id select b.title)
                last = max(from b in Book where b.owner.id == u.id select b.title)
              }
            }
            """
        );

        var (_, countHover, _) = await Shown(session, "count(");
        var (_, anyHover, _) = await Shown(session, "any(");
        var (_, allHover, _) = await Shown(session, "all(");
        var (_, sumHover, _) = await Shown(session, "sum(");
        var (_, avgHover, _) = await Shown(session, "average(");
        var (_, minHover, _) = await Shown(session, "min(");
        var (_, maxHover, _) = await Shown(session, "max(");

        await Assert.That(countHover).Contains("aggregate function").And.Contains("count(");
        await Assert.That(anyHover).Contains("aggregate function").And.Contains("any(");
        await Assert.That(allHover).Contains("aggregate function").And.Contains("all(");
        await Assert.That(sumHover).Contains("aggregate function").And.Contains("sum(");
        await Assert.That(avgHover).Contains("aggregate function").And.Contains("average(");
        await Assert.That(minHover).Contains("aggregate function").And.Contains("min(");
        await Assert.That(maxHover).Contains("aggregate function").And.Contains("max(");
    }

    [Test]
    public async Task A_json_value_read_shows_optional_type_and_null_rules()
    {
        await using var session = await Open("markdown");

        session.Send(
            "json_values.goql",
            """
            module events

            entity Event {
                id: Uuid @primary
                payload: Json
            }

            query read_total() {
                from e in Event
                let city = e.payload["customer"]["city"] as String
                select e {
                    id
                    city
                    total = e.payload["total"] as Decimal
                }
            }
            """
        );

        var castHover = (await session.At(Hover, "json_values.goql", "as Decimal"))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var letHover = (await session.At(Hover, "json_values.goql", "city ="))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var resultHover = (await session.At(Hover, "json_values.goql", "total ="))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        await Assert.That(castHover).Contains("JSON value read");
        await Assert.That(castHover).Contains("Type: `Decimal?`");
        await Assert.That(castHover).Contains("returns null");
        await Assert.That(letHover).Contains("Type: `String?`");
        await Assert.That(resultHover).Contains("member of the result");
    }

    [Test]
    public async Task Hover_shows_key_parameter_by_clause_signature_and_insert_binding_key()
    {
        await using var session = await Open("markdown");

        session.Send(
            "relations.goql",
            """
            module campus

            entity Student { id: Int @primary; name: String }

            entity Room {
                id: Int @primary
                tenant_id: Int
                code: String

                rules {
                    unique(tenant_id, code)
                }
            }

            entity Booking {
                id: Int @primary
                tenant_id: Int
                student: Student
                room: Room by (tenant_id shared, code)
            }

            query by_room(student: Student, room: Room by (tenant_id, code)) {
                from b in Booking
                where b.student == student && b.room == room
                select b { id; student; room }
            }

            mutation book(id: Int, sid: Int, tenant_id: Int, code: String) {
                atomic {
                    with created = (insert Student s { s.id = sid; s.name = "Ana" })
                    insert Booking b {
                        b.id = id
                        b.tenant_id = tenant_id
                        b.student = created
                        b.room.code = code
                    }
                }
            }
            """
        );

        var queryHover = (await session.At(Hover, "relations.goql", "by_room("))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        var roomParamHover = (
            await session.At(Hover, "relations.goql", "room: Room by (tenant_id, code)")
        )["result"]!["contents"]!["value"]!.GetValue<string>();

        var bindingHover = (await session.At(Hover, "relations.goql", "created ="))["result"]![
            "contents"
        ]!["value"]!.GetValue<string>();

        await Assert
            .That(queryHover)
            .Contains("StudentKey student")
            .And.Contains("RoomByTenantIdAndCode room");

        await Assert.That(roomParamHover).Contains("Room by (tenant_id, code)");
        await Assert.That(bindingHover).Contains("Student");
    }

    [Test]
    public async Task Group_alias_keys_and_shaped_group_rows_show_their_types_on_hover()
    {
        await using var session = await Open("plaintext");

        session.Send(
            "units.goql",
            """
            module shop

            query grouped() {
              from b in Book
              group { b.title; owner_name = b.owner.name } by b.owner, title_len = length(b.title) into g
              select {
                g.owner
                g.title_len
                n = count(from x in g where x.owner_name != "" select x.title)
              }
            }
            """
        );

        var (_, groupHover, _) = await Shown(session, "g\n");
        var (_, unnamedKeyHover, _) = await Shown(session, "owner\n");
        var (_, namedKeyHover, _) = await Shown(session, "title_len\n");
        var (_, shapeRowHover, _) = await Shown(session, "x in g");
        var (_, shapeFieldHover, _) = await Shown(session, "owner_name !=");

        await Assert
            .That(groupHover)
            .Contains("group of")
            .And.Contains("owner: User")
            .And.Contains("title_len: Int");

        await Assert.That(unnamedKeyHover).Contains("owner");
        await Assert.That(namedKeyHover).Contains("group key").And.Contains("Type: Int");

        await Assert
            .That(shapeRowHover)
            .Contains("title: String")
            .And.Contains("owner_name: String");

        await Assert.That(shapeFieldHover).Contains("Type: String");
    }

    // The range is of the name under the cursor.
    private static async Task<(string Kind, string Value, string Range)> Shown(
        EditorSession session,
        string marker
    )
    {
        var result = (await session.At(Hover, "units.goql", marker))["result"]!;
        var contents = result["contents"]!;

        return (
            contents["kind"]!.GetValue<string>(),
            contents["value"]!.GetValue<string>(),
            EditorSession.RangeOf(result)
        );
    }

    private static async Task<EditorSession> Open(params string[] formats)
    {
        var project = new SampleProject();
        project.Save("schema.goql", AskedDocuments.Schema);
        var session = await EditorSession.Open(project, contentFormats: formats);
        session.Send("units.goql", AskedDocuments.Units);

        return session;
    }
}
