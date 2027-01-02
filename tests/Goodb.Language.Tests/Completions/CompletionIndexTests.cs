using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

// Feature 039 over feature 063: what an index is offered between its parentheses.
public sealed class CompletionIndexTests
{
    [Test]
    [Arguments("index(n, |);", "where,name,language")]
    [Arguments("postgres::index(n, |);", "where,name,language,using,include")]
    [Arguments("index(n, where: n > 1, |);", "name,language")]
    [Arguments("unique(n, |);", "where,name")]
    [Arguments("unique(n, where: n > 1, |);", "name,language")]
    [Arguments("unique(n, where: \"n > 1\", |);", "name,language")]
    [Arguments("unique(n, where: \"n > 1\", lan|);", "language")]
    [Arguments("unique(n, where: \"n > 1\", |name: \"a\");", "language")]
    public async Task An_index_is_offered_the_names_that_it_does_not_have(
        string rule,
        string expected
    )
    {
        var labels = Asked.Labels(InRules(rule));

        foreach (var name in expected.Split(','))
        {
            await Assert.That(labels).Contains(name);
        }
    }

    [Test]
    [Arguments("index(|);")]
    [Arguments("index(|n);")]
    [Arguments("unique(|);")]
    [Arguments("unique(|n, name: \"a\");")]
    public async Task An_entity_is_offered_its_members_and_what_is_called_over_them(string rule)
    {
        var labels = Asked.Labels(InRules(rule));

        await Assert.That(labels).IsEquivalentTo(["id", "n", "length", "lower", "trim", "upper"]);
    }

    [Test]
    public async Task A_primary_key_is_offered_members_alone() =>
        await Assert.That(Asked.Labels(InRules("primary(|);"))).IsEquivalentTo(["id", "n"]);

    [Test]
    public async Task A_key_is_not_offered_the_member_that_the_include_has()
    {
        var labels = Asked.Labels(InRules("postgres::index(|n, include: (id));"));

        await Assert.That(labels).IsEquivalentTo(["n", "length", "lower", "trim", "upper"]);
    }

    [Test]
    [Arguments("@index(|)", "name")]
    [Arguments("@unique(|)", "name")]
    [Arguments("@primary(|)", "name")]
    [Arguments("@concurrency(|)", "name")]
    [Arguments("@max_length(10, |)", "name")]
    [Arguments("@min(0, |)", "name")]
    [Arguments("@regex(\"^a$\", |)", "name")]
    public async Task A_member_is_offered_the_names_alone(string annotation, string expected)
    {
        var labels = Asked.Labels(
            $"module shop\nentity P {{ id: Int @primary; n: Int {annotation} }}"
        );

        await Assert.That(labels).IsEquivalentTo(expected.Split(','));
    }

    [Test]
    [Arguments("@max_length(|)")]
    [Arguments("@min_length(|)")]
    [Arguments("@length(|)")]
    [Arguments("@min(|)")]
    [Arguments("@max(|)")]
    [Arguments("@min_exclusive(|)")]
    [Arguments("@max_exclusive(|)")]
    [Arguments("@range(|)")]
    [Arguments("@one_of(|)")]
    [Arguments("@regex(|)")]
    [Arguments("@column(|)")]
    [Arguments("@postgres::column_type(|)")]
    [Arguments("@generated(|)")]
    public async Task A_member_annotation_that_takes_no_members_offers_nothing_before_its_value(
        string annotation
    )
    {
        var labels = Asked.Labels(
            $"module shop\nentity P {{ id: Int @primary; n: String {annotation} }}"
        );

        await Assert.That(labels).IsEmpty();
    }

    [Test]
    public async Task Table_and_csharp_annotations_do_not_offer_entity_members()
    {
        await Assert
            .That(
                Asked.Labels(
                    """
                    module shop;

                    @table(|)
                    entity P {
                      id: Int @primary;
                      n: Int;
                    }
                    """
                )
            )
            .IsEquivalentTo(["schema"]);

        await Assert
            .That(Asked.Labels("module shop\nscalar Email extending String @csharp(|)"))
            .IsEmpty();

        await Assert
            .That(
                Asked.Labels(
                    "module shop\nscalar Email extending String @csharp(\"Domain.Email\", |)"
                )
            )
            .IsEquivalentTo(["converter"]);
    }

    // It is wrong already: a member comes before the names, and none of these makes it right.
    [Test]
    [Arguments("unique(name: \"a\", |);")]
    [Arguments("index(where: n > 1, |);")]
    public async Task An_entity_that_names_no_member_is_offered_nothing_after_a_name(string rule) =>
        await Assert.That(Asked.Labels(InRules(rule))).IsEmpty();

    [Test]
    [Arguments("t.|", "venue,name")]
    [Arguments("t.venue, t.|", "name")]
    public async Task A_conflict_target_is_offered_the_members_of_a_partial_unique_index(
        string written,
        string expected
    )
    {
        var labels = Asked.Labels(
            "module shop\n"
                + "entity P { id: Int @primary; n: Int; venue: String; name: String; rules { unique(venue, name, where: n > 0) } }\n"
                + $"mutation put() {{ insert P t matched by {written} {{ t.id = 1 }} else discard }}"
        );

        await Assert.That(labels.Where(x => x != "id")).IsEquivalentTo(expected.Split(','));
    }

    // 077: PostgreSQL finds the index over a key too, and the build of a project for it alone accepts the target.
    [Test]
    public async Task A_conflict_target_is_offered_the_key_with_others_where_PostgreSQL_is_alone()
    {
        var labels = Asked
            .At(
                "module shop\n"
                    + "entity P { id: Int @primary; n: Int; venue: String; rules { unique(id, venue, where: n > 0) } }\n"
                    + "mutation put() { insert P t matched by t.id, t.| { t.id = 1 } else discard }",
                RepositoryProjects.Settings with
                {
                    Database = TargetDatabase.PostgreSql,
                }
            )
            .Items.Select(x => x.Label);

        await Assert.That(labels).Contains("venue");
    }

    // SQLite takes the key of integers as the number of the row, so the build refuses such a target (ORM093).
    [Test]
    public async Task A_conflict_target_is_not_offered_the_key_of_the_row_for_a_partial_unique_index()
    {
        var labels = Asked.Labels(
            "module shop\n"
                + "entity P { id: Int @primary; n: Int; venue: String; rules { unique(id, venue, where: n > 0) } }\n"
                + "mutation put() { insert P t matched by t.| { t.id = 1 } else discard }"
        );

        await Assert.That(labels).Contains("id");
        await Assert.That(labels).DoesNotContain("venue");
    }

    [Test]
    public async Task An_index_is_offered_again_after_one_is_written()
    {
        var labels = Asked.Labels(
            "module shop\nentity P { id: Int @primary; n: Int; s: String; rules { index(n, s)\n|\n} }"
        );

        await Assert.That(labels).Contains("index");
    }

    [Test]
    [Arguments("postgres::policy(|);", "id,tenant,name,account,session.tenant")]
    [Arguments(
        "check(|);",
        "id,tenant,name,account,ticket.code,ticket.number,upper,lower,trim,length,contains,starts_with,ends_with"
    )]
    [Arguments("index(name, where: |);", "id,tenant,name,account,ticket.code,ticket.number")]
    [Arguments("unique(name, where: |);", "id,tenant,name,account,ticket.code,ticket.number")]
    public async Task A_condition_offers_only_what_is_a_single_value(string rule, string expected)
    {
        var schema = $$"""
            module shop;

            session tenant: Uuid;

            entity Account {
              id: Uuid @primary;
            }

            entity Ticket {
              code: String;
              number: Int;

              rules {
                primary(code, number);
              }
            }

            entity Document {
              id: Int @primary;
              title: String;
              folder: Folder;
            }

            entity Folder {
              id: Int @primary;
              tenant: Uuid;
              name: String;
              tags: List<String>;
              account: Account?;
              ticket: Ticket?;
              documents: Map<String, Document>(key: title);
              titles: Set<String>(from: Document, value: title);

              rules {
                {{rule}}
              }
            }
            """;

        var labels = Asked.Labels(schema);

        await Assert.That(labels).IsEquivalentTo(expected.Split(','));
    }

    [Test]
    [Arguments("index(|);", "id,tenant,name,tags,account,ticket,length,lower,trim,upper")]
    [Arguments("unique(|);", "id,tenant,name,account,ticket,length,lower,trim,upper")]
    [Arguments("primary(|);", "id,tenant,name,account,ticket")]
    public async Task Index_and_key_annotations_never_offer_relationship_or_read_collections(
        string rule,
        string expected
    )
    {
        var schema = $$"""
            module shop;

            entity Account {
              id: Uuid @primary;
            }

            entity Ticket {
              code: String;
              number: Int;

              rules {
                primary(code, number);
              }
            }

            entity Document {
              id: Int @primary;
              title: String;
              folder: Folder;
            }

            entity Folder {
              id: Int @primary;
              tenant: Uuid;
              name: String;
              tags: List<String>;
              account: Account?;
              ticket: Ticket?;
              documents: Map<String, Document>(key: title);
              titles: Set<String>(from: Document, value: title);

              rules {
                {{rule}}
              }
            }
            """;

        var labels = Asked.Labels(schema);

        await Assert.That(labels).IsEquivalentTo(expected.Split(','));
    }

    private static string InRules(string rule) =>
        $$"""
            module shop;

            entity P {
              id: Int @primary;
              n: Int;

              rules {
                {{rule}}
              }
            }
            """;
}
