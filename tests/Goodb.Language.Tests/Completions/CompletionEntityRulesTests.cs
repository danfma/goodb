using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Documentation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Completions;

/// <summary>Feature 085: completion, hover, outline, and diagnostics for entity <c>rules</c> blocks.</summary>
public sealed class CompletionEntityRulesTests
{
    [Test]
    public async Task Before_entity_only_table_annotation_is_offered()
    {
        var labels = Asked.Labels("module shop\n@|\nentity Product { id: Int @primary }");

        await Assert.That(labels).IsEquivalentTo(["table"]);
    }

    [Test]
    [Arguments("@index(|)")]
    [Arguments("@index(code, |)")]
    [Arguments("@unique(|)")]
    [Arguments("@primary(|)")]
    [Arguments("@check(|)")]
    [Arguments("@postgres::policy(|)")]
    [Arguments("@postgres::policy(session.|)")]
    [Arguments("@postgres::policy(true, |)")]
    [Arguments("@sqlite::policy(|)")]
    [Arguments("@sqlite::policy(session.|)")]
    public async Task Removed_entity_rule_annotations_before_entity_offer_nothing(string annotation)
    {
        var schema = $$"""
            module shop;

            session tenant_id: Uuid;

            {{annotation}}
            entity Product {
              id: Int @primary;
              code: String;
              tenant_id: Uuid;
            }
            """;

        await Assert.That(Asked.Labels(schema)).IsEmpty();
    }

    [Test]
    [Arguments("abstract entity")]
    [Arguments("trait")]
    public async Task Removed_entity_rule_annotations_before_what_entities_extend_offer_nothing(
        string declaration
    )
    {
        var schema = $$"""
            module shop;

            @index(|)
            {{declaration}} Coded {
              code: String;
            }
            """;

        await Assert.That(Asked.Labels(schema)).IsEmpty();
    }

    [Test]
    public async Task Inside_rules_unprefixed_rule_keywords_are_offered_without_table()
    {
        var labels = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; code: String; rules { | } }"
        );

        await Assert.That(labels).Contains("primary");
        await Assert.That(labels).Contains("unique");
        await Assert.That(labels).Contains("check");
        await Assert.That(labels).Contains("index");
        await Assert.That(labels).Contains("policy");
        await Assert.That(labels).Contains("postgres::index");
        await Assert.That(labels).Contains("postgres::policy");
        await Assert.That(labels).Contains("postgres::check");
        await Assert.That(labels).Contains("sqlite::check");
        await Assert.That(labels).DoesNotContain("table");
    }

    [Test]
    public async Task Inside_rules_database_prefixes_offer_their_rules()
    {
        var pg = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; code: String; rules { postgres::| } }"
        );
        var sqlite = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; code: String; rules { sqlite::| } }"
        );

        await Assert.That(pg).IsEquivalentTo(["policy", "check", "index", "no_overlap"]);
        await Assert.That(sqlite).IsEquivalentTo(["check"]);
    }

    [Test]
    public async Task Inside_rules_unique_offers_entity_members()
    {
        var labels = Asked.Labels(
            "module shop\nentity Product { id: Int @primary; code: String; sku: String; rules { unique(|) } }"
        );

        await Assert.That(labels).Contains("id");
        await Assert.That(labels).Contains("code");
        await Assert.That(labels).Contains("sku");
    }

    [Test]
    public async Task To_one_reference_offers_unique_and_index_annotations()
    {
        var labels = Asked.Labels(
            "module shop\nentity Owner { id: Int @primary }\nentity Product { id: Int @primary; owner: Owner @| }"
        );

        await Assert.That(labels).Contains("unique");
        await Assert.That(labels).Contains("index");
        await Assert.That(labels).Contains("column");
        await Assert.That(labels).Contains("when_deleted");
    }

    [Test]
    public async Task Hover_describes_rules_keyword_rule_names_and_members_inside_rules()
    {
        const string schema = """
            module shop

            entity Booking {
              id: Int @primary
              room_code: String
              starts_at: Int
              ends_at: Int

              rules {
                unique(room_code, starts_at)
                check(starts_at < ends_at)
              }
            }
            """;

        var files = new List<ProjectFile> { new("/sample/shop.goql", schema) };
        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        Hover? HoverAt(string marker)
        {
            var at = schema.IndexOf(marker, System.StringComparison.Ordinal);
            var name = names.At("/sample/shop.goql", at)!;

            return Hovering.Of(project, names, name, _ => schema, NamingConvention.SnakeCase);
        }

        var onRules = HoverAt("rules {");
        var onUnique = HoverAt("unique(room_code");
        var onMember = HoverAt("room_code, starts_at");

        await Assert.That(onRules).IsNotNull();
        await Assert.That(onRules!.Kind).IsEqualTo(NameKind.Rules);
        await Assert.That(onRules.Name).IsEqualTo("rules");
        await Assert.That(onUnique).IsNotNull();
        await Assert.That(onUnique!.Kind).IsEqualTo(NameKind.Rule);
        await Assert.That(onUnique.Name).Contains("unique");
        await Assert.That(onMember).IsNotNull();
        await Assert.That(onMember!.Kind).IsEqualTo(NameKind.Member);
        await Assert.That(onMember.Declaration).IsEqualTo("room_code: String");
    }

    [Test]
    public async Task Outline_lists_rules_under_entity_abstract_entity_and_trait()
    {
        const string schema = """
            module shop

            trait Stamped {
              a: Int
              b: Int

              rules {
                check(a <= b)
              }
            }

            abstract entity Base {
              c: Int
              d: Int

              rules {
                unique(c, d)
              }
            }

            entity Item extending Base, Stamped {
              id: Int @primary
              x: Int
              y: Int

              rules {
                unique(x, y)
              }
            }
            """;

        var symbols = DocumentOutline.Of("/sample/shop.goql", schema, NamingConvention.SnakeCase);

        await Assert
            .That(symbols.Single(x => x.Name == "Stamped").Children.Select(x => x.Kind))
            .Contains(NameKind.Rules);

        await Assert
            .That(symbols.Single(x => x.Name == "Base").Children.Select(x => x.Kind))
            .Contains(NameKind.Rules);

        await Assert
            .That(symbols.Single(x => x.Name == "Item").Children.Select(x => x.Kind))
            .Contains(NameKind.Rules);
    }

    [Test]
    public async Task Diagnostic_for_bad_rule_stands_at_the_rule_line()
    {
        const string schema = """
            module shop

            entity Item {
              id: Int @primary
              a: Int

              rules {
                unique(a, missing)
              }
            }
            """;

        var files = new List<ProjectFile> { new("/sample/shop.goql", schema) };
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings);
        var diagnostic = project.Diagnostics.Single();

        await Assert.That(diagnostic.Descriptor.Id).IsEqualTo("ORM031");
        await Assert.That(diagnostic.Location!.LineSpan.Start.Line).IsEqualTo(7);
    }
}
