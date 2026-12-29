using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 085: entity rules in a <c>rules</c> block after members, one-place rules, and diagnostics ORM620–ORM624.</summary>
public sealed class EntityRulesTests
{
    private const string BaseSchema = """
        module app;

        session tenant_id: Uuid;

        entity Target {
          id: Int @primary;
        }

        entity Pair {
          tenant_id: Int;
          id: Int;

          rules {
            primary(tenant_id, id);
          }
        }

        """;

    [Test]
    [Arguments("entity E { id: Int @primary; a: Int; rules { unique(id, a); } b: Int; }", "ORM620")]
    [Arguments(
        "abstract entity B { a: Int; b: Int; rules { unique(a, b); } c: Int; } entity E extending B { id: Int @primary; }",
        "ORM620"
    )]
    [Arguments(
        "trait T { a: Int; b: Int; rules { unique(a, b); } c: Int; } entity E extending T { id: Int @primary; }",
        "ORM620"
    )]
    public async Task A_member_after_rules_reports_ORM620(string declaration, string expected)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEquivalentTo([expected]);
    }

    [Test]
    [Arguments(
        "entity E { id: Int @primary; a: Int; b: Int; rules { unique(id, a); } rules { unique(id, b); } }"
    )]
    [Arguments(
        "abstract entity B { a: Int; b: Int; rules { unique(a, b); } rules { check(a < b); } } entity E extending B { id: Int @primary; }"
    )]
    [Arguments(
        "trait T { a: Int; b: Int; rules { unique(a, b); } rules { check(a < b); } } entity E extending T { id: Int @primary; }"
    )]
    public async Task A_second_rules_block_reports_ORM621(string declaration)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEquivalentTo(["ORM621"]);
    }

    [Test]
    [Arguments("entity E { id: Int @primary; rules { } }")]
    [Arguments(
        "abstract entity B { a: Int; rules { } } entity E extending B { id: Int @primary; }"
    )]
    [Arguments("trait T { a: Int; rules { } } entity E extending T { id: Int @primary; }")]
    public async Task An_empty_rules_block_reports_ORM622(string declaration)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEquivalentTo(["ORM622"]);
    }

    [Test]
    [Arguments("entity E { id: Int; rules { primary(id); } }", "@primary")]
    [Arguments("entity E { id: Int @primary; code: String; rules { unique(code); } }", "@unique")]
    [Arguments("entity E { id: Int @primary; code: String; rules { index(code); } }", "@index")]
    [Arguments(
        "entity E { id: Int @primary; tags: List<String>; rules { postgres::index(tags, using: \"gin\"); } }",
        "@postgres::index(using: \"gin\")"
    )]
    [Arguments("entity E { id: Int @primary; n: Int; rules { check(n > 0); } }", "@check(n > 0)")]
    [Arguments(
        "entity E { id: Int @primary; target: Target; rules { unique(target); } }",
        "@unique"
    )]
    [Arguments("entity E { id: Int @primary; target: Target; rules { index(target); } }", "@index")]
    [Arguments("entity E { id: Int @primary; pair: Pair; rules { unique(pair); } }", "@unique")]
    public async Task A_single_own_member_rule_in_rules_reports_ORM623(
        string declaration,
        string suggested
    )
    {
        var diagnostics = Diagnostics(BaseSchema + declaration);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM623"]);
        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains(suggested);
    }

    [Test]
    [Arguments("entity E { id: Int @primary; code: String; rules { index(code desc); } }")]
    [Arguments(
        "entity E { id: Int @primary; code: String; active: Bool; rules { unique(code, where: active); } }"
    )]
    [Arguments(
        "entity E { id: Int @primary; code: String; active: Bool; rules { index(code, where: active); } }"
    )]
    [Arguments(
        "entity E { id: Int @primary; code: String; name: String; rules { postgres::index(code, include: (name)); } }"
    )]
    [Arguments("entity E { id: Int @primary; pair: Pair; rules { unique(pair.id); } }")]
    [Arguments(
        "abstract entity B { id: Int; code: String; n: Int; } entity E extending B { rules { primary(id); unique(code); index(code); check(n > 0); } }"
    )]
    [Arguments(
        "trait T { code: String; n: Int; } entity E extending T { id: Int @primary; rules { unique(code); index(code); check(n > 0); } }"
    )]
    [Arguments(
        "entity E { id: Int @primary; code: String; rules { check(\"length(code) > 0\", language: \"sql\", name: \"c_len\"); } }"
    )]
    [Arguments(
        "entity E { id: Int @primary; code: String @check(\"length(code) > 0\", language: \"sql\", name: \"c_len\"); }"
    )]
    [Arguments("entity E { id: Int @primary; a: Int; b: Int; rules { check(a < b); } }")]
    [Arguments("entity E { id: Int @primary; rules { check(1 == 1); } }")]
    [Arguments("entity E { id: Int @primary; target: Target; rules { check(target > 0); } }")]
    [Arguments(
        "entity E { id: Int @primary; tenant_id: Uuid; rules { postgres::policy(tenant_id == session::tenant_id); } }"
    )]
    public async Task Rules_that_belong_in_rules_are_accepted(string declaration)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("entity E { id: Int @primary; code: String @unique(where: code != \"\"); }")]
    [Arguments("entity E { id: Int @primary; code: String @index(where: code != \"\"); }")]
    [Arguments("entity E { id: Int @primary; code: String @postgres::index(include: (id)); }")]
    [Arguments("entity E { id: Int @primary; target: Target? @unique(where: id > 0); }")]
    [Arguments(
        "entity E { id: Int @primary; tags: List<String> @postgres::index(include: (id)); }"
    )]
    public async Task Where_and_include_on_a_member_report_ORM624(string declaration)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEquivalentTo(["ORM624"]);
    }

    [Test]
    [Arguments(
        "entity E { id: Int @primary; tags: List<String> @postgres::index(using: \"gin\"); }"
    )]
    [Arguments("entity E { id: Int @primary; target: Target @unique; }")]
    [Arguments("entity E { id: Int @primary; target: Target @unique(name: \"u_target\"); }")]
    [Arguments("entity E { id: Int @primary; pair: Pair @unique; }")]
    [Arguments("entity E { id: Int @primary; target: Target @index; }")]
    public async Task Member_annotations_for_single_own_members_are_accepted(string declaration)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEmpty();
    }

    [Test]
    [Arguments("@unique(a, b) entity E { id: Int @primary; a: Int; b: Int; }")]
    [Arguments(
        "@check(a < b) abstract entity B { a: Int; b: Int; } entity E extending B { id: Int @primary; }"
    )]
    [Arguments(
        "@unique(a, b) trait T { a: Int; b: Int; } entity E extending T { id: Int @primary; }"
    )]
    [Arguments("entity E { id: Int @primary; a: Int; b: Int; rules { @unique(a, b); } }")]
    public async Task Old_entity_rule_forms_in_schema_report_ORM105(string declaration)
    {
        var ids = Ids(BaseSchema + declaration);

        await Assert.That(ids).IsEquivalentTo(["ORM105"]);
    }

    [Test]
    [Arguments("create @unique(a, b) entity E { id: Int @primary; a: Int; b: Int; }", "ORM105")]
    [Arguments("create entity E { id: Int @primary; rules { } }", "ORM622")]
    [Arguments(
        "create entity E { id: Int @primary; a: Int; rules { unique(id, a); } b: Int; }",
        "ORM620"
    )]
    [Arguments(
        "create entity E { id: Int @primary; a: Int; b: Int; rules { unique(id, a); } rules { unique(id, b); } }",
        "ORM621"
    )]
    [Arguments("create entity E { id: Int @primary; a: Int; rules { unique(a); } }", "ORM623")]
    [Arguments(
        "create entity E { id: Int @primary; a: Int; rules { check(a > 0, name: \"pos\"); } }",
        "ORM623"
    )]
    [Arguments("create entity E { id: Int @primary; a: Int @unique(where: a > 0); }", "ORM624")]
    [Arguments("alter entity E { add @unique(a, b); }", "ORM105")]
    [Arguments("alter entity E { remove @unique(a, b); }", "ORM105")]
    [Arguments("alter entity E { adopt @index(a, b); }", "ORM105")]
    public async Task Migration_rules_enforce_085_diagnostics(string migration, string expected)
    {
        var file = MigrationParser.Parse("migrations/0001_test.goml", migration);

        await Assert.That(file.Diagnostics.Select(x => x.Descriptor.Id)).IsEquivalentTo([expected]);
    }

    [Test]
    public async Task Contextual_rule_words_stay_free_as_member_names()
    {
        const string schema = """
            module app;

            entity Words {
              id: Int @primary;
              rules: String;
              unique: Int;
              index: String;
              check: Bool;
              primary: Int;
              policy: String;
            }
            """;

        await Assert.That(Ids(schema)).IsEmpty();

        const string migration = """
            create module app;
            create entity Words {
              id: Int @primary;
              rules: String;
              unique: Int;
              index: String;
              check: Bool;
              primary: Int;
              policy: String;
            }
            """;

        var parsed = MigrationParser.Parse("migrations/0001_words.goml", migration);

        await Assert.That(parsed.Diagnostics).IsEmpty();

        const string alter = """
            module app;
            alter entity Words {
              add rules: String = "";
              add unique: Int = 0;
              add index: String = "";
              add check: Bool = false;
              add primary: Int = 0;
              add policy: String = "";
            }
            """;

        var parsedAlter = MigrationParser.Parse("migrations/0002_alter_words.goml", alter);

        await Assert.That(parsedAlter.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Quoted_GoodbQL_check_over_single_own_member_in_rules_is_ORM623()
    {
        var ids = Ids(
            BaseSchema
                + "entity E { id: Int @primary; amount: Int; rules { check(\"amount > 0\"); } }"
        );

        await Assert.That(ids).Contains("ORM623");
    }

    [Test]
    public async Task Foreign_key_is_not_a_rule_in_rules()
    {
        var diagnostics = Diagnostics(
            BaseSchema
                + "entity E { id: Int @primary; target_id: Int; rules { foreign key(target_id) to Target(id); } }"
        );

        await Assert.That(diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task Primary_unique_and_index_over_one_member_have_one_name_in_both_places()
    {
        // Primary and unique over one scalar column produce identical names via OfMember and OfEntity.
        foreach (var table in new[] { "item", new string('a', 60) })
        {
            await Assert
                .That(ConstraintNames.OfMember(ConstraintKind.Primary, table, "id"))
                .IsEqualTo(ConstraintNames.OfEntity(ConstraintKind.Primary, table, ["id"]));

            await Assert
                .That(ConstraintNames.OfMember(ConstraintKind.Unique, table, "email"))
                .IsEqualTo(ConstraintNames.OfEntity(ConstraintKind.Unique, table, ["email"]));
        }

        // Single-member rules on a concrete entity match the SQL names of the same rules on an inherited member in rules.
        const string onMemberSchema = """
            module app;
            entity Owner { id: Int @primary; }
            entity Room { wing: Int; num: Int; rules { primary(wing, num); } }
            entity Card {
              id: Int @primary;
              email: String @unique @index;
              tags: List<String> @postgres::index(using: "gin");
              owner: Owner @unique @index;
              room: Room @unique @index;
            }
            """;

        const string inRulesSchema = """
            module app;
            entity Owner { id: Int @primary; }
            entity Room { wing: Int; num: Int; rules { primary(wing, num); } }
            trait CardFields {
              id: Int;
              email: String;
              tags: List<String>;
              owner: Owner;
              room: Room;
            }
            entity Card extending CardFields {
              rules {
                primary(id);
                unique(email);
                index(email);
                postgres::index(tags, using: "gin");
                unique(owner);
                index(owner);
                unique(room);
                index(room);
              }
            }
            """;

        var onMember = DatabaseLowering
            .Lower(
                [SchemaReader.Read("schema/app.goql", onMemberSchema, NamingConvention.SnakeCase)],
                NamingConvention.SnakeCase
            )
            .Tables.Single(x => x.Table.Name == "card");

        var inRules = DatabaseLowering
            .Lower(
                [SchemaReader.Read("schema/app.goql", inRulesSchema, NamingConvention.SnakeCase)],
                NamingConvention.SnakeCase
            )
            .Tables.Single(x => x.Table.Name == "card");

        static string ConstraintSummary(CreateTableStatement table)
        {
            var names = (table.TableConstraints ?? []).Select(x => $"{x.Kind}:{x.Name}").ToList();

            if (table.Columns.Any(x => x.PrimaryKey))
            {
                names.Add(
                    $"{ConstraintIrKind.PrimaryKey}:{ConstraintNames.OfColumnKey(table.Table.Name)}"
                );
            }

            return string.Join(",", names.OrderBy(x => x, StringComparer.Ordinal));
        }

        await Assert.That(ConstraintSummary(onMember)).IsEqualTo(ConstraintSummary(inRules));

        await Assert
            .That(
                string.Join(
                    ",",
                    onMember
                        .Indexes.Select(x => $"{x.IsUnique}:{x.Name}")
                        .OrderBy(x => x, System.StringComparer.Ordinal)
                )
            )
            .IsEqualTo(
                string.Join(
                    ",",
                    inRules
                        .Indexes.Select(x => $"{x.IsUnique}:{x.Name}")
                        .OrderBy(x => x, System.StringComparer.Ordinal)
                )
            );
    }

    private static string[] Ids(string source) => [.. Diagnostics(source).Select(x => x.Id)];

    private static Microsoft.CodeAnalysis.Diagnostic[] Diagnostics(string source) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", source))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics,
        ];
}
