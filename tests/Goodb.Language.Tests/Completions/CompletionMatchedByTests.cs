using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 083: completion for <c>matched by … else</c> and <c>update … matched by … else insert</c>.</summary>
public sealed class CompletionMatchedByTests
{
    private const string Schema = """
        module app

        entity Page {
            id: Int @primary
            path: String @unique
            first_visit: Int
            last_visit: Int
            visits: Int
        }

        entity KeywordRow {
            id: Int @primary
            matched: String @unique
            same: String
            except: String
            keep: Int
            discard: Int
        }

        record PageInput {
            id: Int
            path: String
            at: Int
        }

        """;

    [Test]
    public async Task Does_not_offer_the_primary_key_in_else_update()
    {
        const string source = """
            module app

            entity Page {
              id: Int @primary
              path: String @unique
              visits: Int
            }

            mutation m(id: Int, path: String) {
              insert Page p matched by p.path { p.id = id; p.path = path; p.visits = 1 }
              else update { p.|
            """;

        var labels = Asked.At(source).Items.Select(x => x.Label).ToList();

        await Assert.That(labels).Contains("visits");
        await Assert.That(labels).DoesNotContain("id");
    }

    [Test]
    [Arguments("insert Page p |", "matched,{ … }")]
    [Arguments("insert Page p matched |", "by")]
    [Arguments("insert Page p matched by |", "p.id,p.path")]
    [Arguments("insert Page p matched by p.path |", "where,{ … }")]
    [Arguments(
        "insert Page p matched by p.path { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } |",
        "else"
    )]
    [Arguments(
        "insert Page p matched by p.path { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } else |",
        "update,discard,keep"
    )]
    [Arguments(
        "insert Page p { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } else |",
        "discard"
    )]
    [Arguments(
        "insert Page p matched by p.path { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } else update |",
        "same,if"
    )]
    [Arguments(
        "insert Page p matched by p.path { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } else update same |",
        "except,if"
    )]
    [Arguments(
        "insert Page p matched by p.path { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } else update same if p.last_visit <= at |",
        "else,returning"
    )]
    [Arguments(
        "insert Page p matched by p.path { p.id = id; p.path = path; p.first_visit = at; p.last_visit = at; p.visits = 1 } else update same if p.last_visit <= at else |",
        "keep,discard"
    )]
    [Arguments("update Page p |", "matched,where")]
    [Arguments("update Page p matched |", "by")]
    [Arguments("update Page p matched by |", "p.id,p.path")]
    [Arguments("update Page p matched by p.path == path |", "where")]
    [Arguments("update Page p matched by p.path == path { p.last_visit = at } |", "else")]
    [Arguments("update Page p matched by p.path == path { p.last_visit = at } else |", "insert")]
    [Arguments(
        "update Page p matched by p.path == path { p.last_visit = at } else insert |",
        "same"
    )]
    [Arguments(
        "update Page p matched by p.path == path { p.last_visit = at } else insert same |",
        "except"
    )]
    public async Task Matched_by_and_else_words_are_offered_at_each_position(
        string body,
        string expected
    )
    {
        var labels = Mutation(body);

        foreach (var word in expected.Split(','))
        {
            await Assert.That(labels).Contains(word);
        }
    }

    // 'venue' gives the columns of 'buffet' and 'venue_id', so a key that has it is written by 'buffet' too (ORM091).
    [Test]
    [Arguments("insert Shift s matched by s.venue, s.name { … } else update { s.| }", "note")]
    [Arguments("insert Shift s matched by s.venue, s.name { … } else update { | }", "s.note")]
    [Arguments(
        "insert Shift s matched by s.venue, s.name { … } else update same except s.|",
        "note"
    )]
    [Arguments(
        "insert Shift s matched by s.id { … } else update { s.| }",
        "buffet,name,note,venue"
    )]
    [Arguments(
        "insert Shift s matched by s.id { … } else update same except s.|",
        "buffet,name,note,venue"
    )]
    [Arguments(
        "update Shift s matched by s.venue == venue, s.name == name { s.| } else insert { s.id = id }",
        "note"
    )]
    [Arguments(
        "update Shift s matched by s.venue == venue, s.name == name { s.note = note } else insert same except s.|",
        "note"
    )]
    [Arguments("insert Shift s matched by s.venue, s.name { … } else update { s.venue.| }", "")]
    [Arguments("insert Shift s matched by s.id { … } else update { s.venue.| }", "id")]
    [Arguments(
        "update Shift s matched by s.venue == venue, s.name == name { s.venue.| } else insert { s.id = id }",
        ""
    )]
    public async Task What_the_key_has_is_not_offered_as_what_is_updated(
        string body,
        string expected
    )
    {
        const string shifts = """
            module app
            entity Venue { buffet: Uuid; id: Int; rules { primary(buffet, id) } }
            entity Shift {
              id: Int @primary
              buffet: Uuid
              venue: Venue by (buffet shared, id)
              name: String
              note: String
              rules { unique(venue, name) }
            }
            mutation put(id: Int, venue: Venue, buffet: Uuid, name: String, note: String) {
            """;

        const string whole =
            "{ s.id = id; s.buffet = buffet; s.venue = venue; s.name = name; s.note = note }";

        var offered = Labels($"{shifts}\n{body.Replace("{ … }", whole)} }}");

        await Assert.That(string.Join(",", offered.Order())).IsEqualTo(expected);
    }

    // What 'matched by' names is written by it, and the build refuses a part of it again (ORM028, ORM636).
    [Test]
    [Arguments("l.code == code", "no")]
    [Arguments("l.order == order, l.number == number", "")]
    [Arguments("l.order.no == no, l.number == number", "")]
    public async Task Else_insert_offers_the_parts_of_a_reference_of_the_primary_key(
        string matched,
        string expected
    )
    {
        var offered = Labels(
            $$"""
            module app
            entity Order { no: Int @primary }
            entity Line {
              order: Order
              number: Int
              code: String @unique
              note: String
              rules { primary(order, number) }
            }
            mutation put(order: Order, no: Int, number: Int, code: String, note: String) {
              update Line l matched by {{matched}} { l.note = note } else insert { l.order.| }
            }
            """
        );

        await Assert.That(string.Join(",", offered)).IsEqualTo(expected);
    }

    [Test]
    public async Task Insert_from_list_offers_matched_after_row_source()
    {
        var source =
            Schema
            + """
                mutation load(rows: List<PageInput>) {
                    insert Page p from row in rows |
                }
                """;

        var labels = Labels(source);

        await Assert.That(labels).Contains("matched");
        await Assert.That(labels).Contains("{ … }");
    }

    [Test]
    public async Task Contextual_keywords_stay_usable_as_member_and_parameter_names_in_completion()
    {
        var source =
            Schema
            + """
                mutation save(id: Int, matched: String, same: String, except: String, keep: Int, discard: Int) {
                    insert KeywordRow k matched by k.| {
                        k.id = id
                        k.matched = matched
                        k.same = same
                        k.except = except
                        k.keep = keep
                        k.discard = discard
                    } else update same except; k.except if k.keep <= keep else keep
                    returning k
                }
                """;

        await Assert.That(Labels(source)).Contains("matched");

        var valueSource =
            Schema
            + """
                mutation save(id: Int, matched: String, same: String, except: String, keep: Int, discard: Int) {
                    insert KeywordRow k matched by k.matched {
                        k.id = id
                        k.matched = |
                    } else discard
                }
                """;

        var valueLabels = Labels(valueSource);

        await Assert.That(valueLabels).Contains("matched");
        await Assert.That(valueLabels).Contains("same");
        await Assert.That(valueLabels).Contains("except");
        await Assert.That(valueLabels).Contains("keep");
        await Assert.That(valueLabels).Contains("discard");
    }

    [Test]
    public async Task A_from_alias_declaration_inside_an_aggregate_is_offered_nothing()
    {
        var source =
            Schema
            + """
                query q(id: Int) {
                    from p in Page
                    select { total = sum(from |q in Page select q.visits) }
                }
                """;

        await Assert.That(Labels(source)).IsEmpty();
    }

    private static IReadOnlyList<string> Mutation(string body) =>
        Labels(
            Schema
                + $$"""
                mutation save(id: Int, path: String, at: Int) {
                    {{body}}
                }
                """
        );

    private static IReadOnlyList<string> Labels(string marked) => Asked.Labels(marked);
}
