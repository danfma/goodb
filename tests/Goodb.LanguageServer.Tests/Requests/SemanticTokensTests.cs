using System.Text.Json.Nodes;
using Goodb.LanguageServer.Tests.Client;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.LanguageServer.Tests.Requests;

// Feature 039, second slice: the color of each name, from what the library says it names.
public sealed class SemanticTokensTests
{
    private const string Full = "textDocument/semanticTokens/full";
    private const string Refresh = "workspace/semanticTokens/refresh";

    private const string Schema = """
        module shop

        entity User {
          id: Uuid @primary
          name: String
        }

        entity Book {
          id: Uuid @primary
          title: String
          owner: User
        }

        """;

    private const string Units = """
        module shop

        query titles(wanted: String) {
          from b in Book
          let next = b.owner.name
          where b.title == wanted
          select { next; b.title }
        }

        """;

    [Test]
    public async Task The_capability_has_the_legend_of_the_tokens()
    {
        await using var session = await Open();

        var provider = session.Capabilities["semanticTokensProvider"]!;

        await Assert.That(provider["full"]!.GetValue<bool>()).IsTrue();
        await Assert
            .That(Names(provider["legend"]!["tokenTypes"]!))
            .IsEqualTo(
                "namespace,type,parameter,variable,property,function,method,decorator,keyword"
            );
        await Assert
            .That(Names(provider["legend"]!["tokenModifiers"]!))
            .IsEqualTo("defaultLibrary,readonly");
    }

    [Test]
    public async Task Each_name_that_is_resolved_has_a_token_in_order()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send("units.goql", Units);

        var tokens = await Tokens(session, "units.goql");

        await Assert
            .That(tokens)
            .IsEqualTo(
                "shop=namespace titles=function wanted=parameter String=type.defaultLibrary "
                    + "b=variable Book=type "
                    + "next=variable.readonly b=variable owner=property name=property "
                    + "b=variable title=property wanted=parameter "
                    + "next=variable.readonly b=variable title=property"
            );
    }

    // Feature 081: 'stream' before 'query' is left to the grammar as a keyword, while 'stream' as a name gets its token.
    [Test]
    public async Task Stream_before_query_is_not_mistaken_for_a_name_while_names_called_stream_keep_their_tokens()
    {
        await using var session = await Open();

        session.Project.Save(
            "schema.goql",
            "module shop\nentity Channel { id: Uuid @primary; stream: String }\n"
        );

        session.Send(
            "units.goql",
            "module shop\nstream query stream(stream: String) {\n  from c in Channel where c.stream == stream select c\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert
            .That(tokens)
            .IsEqualTo(
                "shop=namespace stream=function stream=parameter String=type.defaultLibrary "
                    + "c=variable Channel=type c=variable stream=property stream=parameter c=variable"
            );
    }

    // Feature 070: 'atomic' is a word only where a block follows it, so no grammar alone can tell it.
    [Test]
    public async Task The_word_of_a_block_is_a_keyword_and_its_mode_a_property()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send(
            "units.goql",
            "module shop\nmutation rename(atomic: String) {\n  atomic(mode: \"checkpoint\") {\n"
                + "    update Book b where b.title == atomic set { b.title = atomic }\n  }\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert.That(tokens).Contains("atomic=keyword mode=property");
        await Assert.That(tokens).EndsWith("title=property atomic=parameter");
    }

    // '??=' is read as the long form (078), and gives no token of its own to a name that is not written.
    [Test]
    public async Task A_fallback_assignment_has_the_tokens_of_its_names_alone()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);

        session.Send(
            "units.goql",
            "module shop\n\nmutation name(id: Uuid, to: String) { update Book b where b.id == id set { b.title ??= to } }\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert
            .That(tokens)
            .IsEqualTo(
                "shop=namespace name=function id=parameter Uuid=type.defaultLibrary to=parameter "
                    + "String=type.defaultLibrary Book=type b=variable b=variable id=property id=parameter "
                    + "b=variable title=property to=parameter"
            );
    }

    [Test]
    [Arguments("utf-8")]
    [Arguments("utf-16")]
    public async Task Positions_are_counted_in_the_encoding_that_was_agreed(string encoding)
    {
        await using var session = await Open(encoding);

        // Two UTF-16 units and four bytes, before the names of the line.
        session.Send(
            "units.goql",
            "module shop\nentity A {\n  id: Uuid @primary\n  name: String @check(name != \"😀\" && name != \"x\")\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert.That(tokens).EndsWith("check=decorator name=property name=property");
    }

    [Test]
    public async Task The_answer_is_of_the_text_of_the_last_edit()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send("units.goql", Units);
        await Tokens(session, "units.goql");

        session.SendChanges(
            "units.goql",
            session.Edit(
                "units.goql",
                Units.IndexOf("wanted", StringComparison.Ordinal),
                0,
                "very_"
            )
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert.That(tokens).Contains("very_wanted=parameter");
    }

    [Test]
    public async Task Aggregate_functions_are_defaultLibrary_while_names_called_count_keep_their_tokens()
    {
        await using var session = await Open();

        session.Project.Save(
            "schema.goql",
            "module shop\nentity User { id: Uuid @primary; name: String; count: Int; books: Set<Book>(owner: owner) }\n"
                + "entity Book { id: Uuid @primary; title: String; owner: User }\n"
        );

        session.Send(
            "units.goql",
            "module shop\nquery q(count: Int, wanted: String) {\n  from u in User\n  "
                + "where any(from b in u.books where b.title == wanted) && u.count == count\n  "
                + "select { n = count(u.books); s = sum(from b in u.books select length(b.title)) }\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert.That(tokens).Contains("count=parameter");
        await Assert.That(tokens).Contains("any=function.defaultLibrary");
        await Assert.That(tokens).Contains("u=variable count=property count=parameter");

        await Assert
            .That(tokens)
            .Contains("count=function.defaultLibrary u=variable books=property");

        await Assert.That(tokens).Contains("sum=function.defaultLibrary");
    }

    [Test]
    public async Task Group_alias_is_variable_and_group_keys_are_properties()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);

        session.Send(
            "units.goql",
            "module shop\nquery q() {\n  from b in Book\n  group b by owner = b.owner, b.title into g\n  "
                + "select { g.owner; g.title; n = count(g) }\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert
            .That(tokens)
            .Contains(
                "owner=property b=variable owner=property b=variable title=property g=variable"
            );

        await Assert.That(tokens).Contains("g=variable owner=property g=variable title=property");

        await Assert.That(tokens).Contains("count=function.defaultLibrary g=variable");
    }

    [Test]
    public async Task The_member_after_each_is_a_property_as_in_the_long_form()
    {
        await using var session = await Open();

        session.Project.Save(
            "schema.goql",
            "module shop\nentity User { id: Uuid @primary; books: Set<Book> }\n"
                + "entity Book { id: Uuid @primary; pages: Int; owner: User }\n"
        );

        session.Send(
            "units.goql",
            "module shop\nquery q() {\n  from u in User\n  select { s = sum(u.books.each.pages) }\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert
            .That(tokens)
            .Contains(
                "sum=function.defaultLibrary u=variable books=property each=variable pages=property"
            );
    }

    [Test]
    public async Task The_types_that_the_nodes_of_a_shape_build_have_tokens()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send(
            "units.goql",
            "module shop\nquery all() {\n  from b in Book\n  "
                + "select b { owner: { name } into App.Owner } into App.Card\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert
            .That(tokens)
            .Contains("owner=property name=property App=type Owner=type App=type Card=type");
    }

    // Names are kept of the open documents alone: one that is opened after the analysis has to be analyzed again, also
    // when its text is the one that was read from the disk.
    [Test]
    public async Task A_file_that_is_opened_with_the_text_it_has_on_the_disk_has_its_tokens()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send("units.goql", Units);
        await Tokens(session, "units.goql");

        session.Send("schema.goql", Schema);

        await Assert.That(await Tokens(session, "schema.goql")).Contains("User=type");
    }

    [Test]
    public async Task A_name_that_is_not_resolved_has_no_token()
    {
        await using var session = await Open();
        session.Send(
            "units.goql",
            "module shop\nquery all() {\n  from b in Missing\n  select b\n}\n"
        );

        var tokens = await Tokens(session, "units.goql");

        await Assert.That(tokens).IsEqualTo("shop=namespace all=function b=variable b=variable");
    }

    [Test]
    public async Task A_change_of_another_file_that_changes_what_the_names_mean_asks_to_refresh()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send("units.goql", Units);
        await Tokens(session, "units.goql");

        session.Send("schema.goql", Schema.Replace("entity Book", "entity Novel"));

        var asked = await session.Client.Next(x => x["method"]?.GetValue<string>() == Refresh);

        await Assert.That(asked.ContainsKey("id")).IsTrue();
        await Assert.That(asked.ContainsKey("params")).IsFalse();
        await Assert.That(await Tokens(session, "units.goql")).DoesNotContain("Book=type");
    }

    [Test]
    public async Task A_change_that_leaves_the_tokens_as_they_were_asks_nothing()
    {
        await using var session = await Open();
        session.Project.Save("schema.goql", Schema);
        session.Send("units.goql", Units);
        await Tokens(session, "units.goql");

        session.Send("schema.goql", Schema + "# a comment\n");
        var drained = await session.Client.Drain(TimeSpan.FromMilliseconds(500));

        await Assert.That(drained.Any(x => x["method"]?.GetValue<string>() == Refresh)).IsFalse();
    }

    [Test]
    public async Task A_client_that_does_not_refresh_is_not_asked_to()
    {
        await using var session = await Open(refreshes: false);
        session.Project.Save("schema.goql", Schema);
        session.Send("units.goql", Units);
        await Tokens(session, "units.goql");

        session.Send("schema.goql", Schema.Replace("entity Book", "entity Novel"));
        var drained = await session.Client.Drain(TimeSpan.FromMilliseconds(500));

        await Assert.That(drained.Any(x => x["method"]?.GetValue<string>() == Refresh)).IsFalse();
    }

    [Test]
    public async Task Matched_by_else_and_contextual_keyword_names_receive_semantic_tokens()
    {
        await using var session = await Open();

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

            mutation save_entry(id: Int, matched: String, same: String, except: String, keep: Int, discard: Int) {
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

        var tokens = await Tokens(session, "matched.goql");

        await Assert.That(tokens).Contains("e=variable matched=property");
        await Assert.That(tokens).Contains("e=variable except=property");
        await Assert.That(tokens).Contains("e=variable keep=property keep=parameter");
        await Assert.That(tokens).Contains("e=variable matched=property matched=parameter");
        await Assert.That(tokens).Contains("e=variable discard=property discard=parameter");
    }

    private static Task<EditorSession> Open(string? encoding = null, bool refreshes = true) =>
        EditorSession.Open(
            new SampleProject(),
            encoding is null ? null : [encoding],
            refreshesTokens: refreshes
        );

    private static string Names(JsonNode array) =>
        string.Join(",", array.AsArray().Select(x => x!.GetValue<string>()));

    // The tokens of an open document, as 'text=type.modifier', once they are checked to be in order and apart.
    private static async Task<string> Tokens(EditorSession session, string name)
    {
        var answer = await session.Client.Request(
            Full,
            new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = session.Project.UriOf(name) },
            }
        );

        var data = answer["result"]!["data"]!.AsArray().Select(x => x!.GetValue<int>()).ToArray();
        var legend = session.Capabilities["semanticTokensProvider"]!["legend"]!;
        var types = legend["tokenTypes"]!.AsArray();
        var modifiers = legend["tokenModifiers"]!.AsArray();
        var lines = session.TextOf(name).Split('\n');
        var (line, character, end) = (0, 0, 0);
        var tokens = new List<string>();

        for (var i = 0; i < data.Length; i += 5)
        {
            line += data[i];
            character = data[i] == 0 ? character + data[i + 1] : data[i + 1];
            end = data[i] == 0 ? end : 0;

            await Assert.That(character).IsGreaterThanOrEqualTo(end);
            end = character + data[i + 2];

            var type = types[data[i + 3]]!.GetValue<string>();
            var named = Enumerable
                .Range(0, modifiers.Count)
                .Where(x => (data[i + 4] & (1 << x)) != 0)
                .Select(x => "." + modifiers[x]!.GetValue<string>());

            tokens.Add(
                $"{Cut(lines[line], character, data[i + 2], session.Encoding)}={type}{string.Concat(named)}"
            );
        }

        return string.Join(" ", tokens);
    }

    private static string Cut(string line, int start, int length, string encoding)
    {
        if (encoding != "utf-8")
        {
            return line.Substring(start, length);
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(line);

        return System.Text.Encoding.UTF8.GetString(bytes, start, length);
    }
}
