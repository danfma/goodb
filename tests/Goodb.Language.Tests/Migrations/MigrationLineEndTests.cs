using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

/// <summary>Feature 090: line-ended items, <c>ORM655</c>, and <c>ORM656</c> in <c>.goml</c> migrations.</summary>
public sealed class MigrationLineEndTests
{
    [Test]
    public async Task Reads_every_migration_statement_and_change_without_semicolons()
    {
        var file = Parse(
            """
            module app
            create module billing @schema("bill")
            create @table("tb_customer") entity Customer {
              id: Long @primary @generated
              email: String
                @unique
              a: Int
              b: Int

              rules {
                unique(a, b)
                check(a > 0)
              }
            }
            alter entity Customer {
              add phone: String?
              rename email to mail
              keep mail
              drop phone
              add check(b > 0, name: "positive_b")
              remove check(name: "positive_b")
            }
            alter module billing @schema("pay")
            rename entity Customer to Account
            keep entity Account
            restore entity Account
            drop entity Account
            declare {
              drop module billing
            } run {
              sql { SELECT 1; SELECT 2; }
              todo
            }
            sql { SELECT 1; }
            todo
            """
        );

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(12);
    }

    [Test]
    public async Task Accepts_semicolon_between_two_items_on_one_line_and_before_closing_brace()
    {
        var file = Parse(
            "module app; drop entity A; alter entity B { add x: Int; drop y }; sql { SELECT 1; }"
        );

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(4);
    }

    [Test]
    public async Task Treats_CrLf_and_end_of_file_without_newline_as_item_ends()
    {
        var file = Parse(
            "module app\r\ncreate entity A {\r\n  id: Int @primary\r\n}\r\ndrop entity A"
        );

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(3);
    }

    [Test]
    public async Task Multiline_block_comment_ends_an_item_while_single_line_block_comment_does_not()
    {
        var multiline = Parse("drop entity A /* breaks\nline */ drop entity B");
        var singleLine = Parse("drop entity A /* same line */ drop entity B");

        await Assert.That(Messages(multiline)).IsEmpty();
        await Assert.That(Places(singleLine)).IsEqualTo("ORM655(1,14)");
    }

    [Test]
    [Arguments("module app drop entity A", "ORM655(1,11)")]
    [Arguments("create entity A { id: Int @primary name: String }", "ORM655(1,35)")]
    [Arguments("alter entity A { add x: Int drop y }", "ORM655(1,28)")]
    [Arguments(
        "create entity A {\n  id: Int @primary\n  a: Int\n  b: Int\n  rules { unique(a, b) check(a > 0) }\n}",
        "ORM655(5,23)"
    )]
    [Arguments(
        "create entity A { id: Int @primary } create entity B { id: Int @primary }",
        "ORM655(1,37)"
    )]
    [Arguments("alter entity A { drop x } alter entity B { drop y }", "ORM655(1,26)")]
    [Arguments("alter module m @schema(\"s\") drop entity C", "ORM655(1,28)")]
    [Arguments("declare { drop entity A } run { todo } drop entity B", "ORM655(1,39)")]
    [Arguments("sql { SELECT 1; } sql { SELECT 2; }", "ORM655(1,18)")]
    [Arguments("insert A a { a.id = 1 } insert B b { b.id = 2 }", "ORM655(1,24)")]
    [Arguments("insert A a { a.id = 1 a.name = \"x\" }", "ORM655(1,22)")]
    public async Task Reports_ORM655_between_two_items_on_one_line(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    public async Task Accepts_semicolon_between_block_ended_migration_statements_on_one_line()
    {
        var file = Parse(
            "create entity A { id: Int @primary }; create entity B { id: Int @primary }; sql { SELECT 1; }; sql { SELECT 2; }; insert A a { a.id = 1 }; insert B b { b.id = 2 }"
        );

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(6);
    }

    [Test]
    [Arguments("create entity A { id: Int @primary, name: String }", "ORM656(1,35)")]
    [Arguments("alter entity A { add x: Int, drop y }", "ORM656(1,28)")]
    [Arguments(
        "create entity A {\n  id: Int @primary\n  a: Int\n  b: Int\n  rules {\n    unique(a, b),\n    check(a > 0)\n  }\n}",
        "ORM656(6,17)"
    )]
    [Arguments("insert A a { a.id = 1, a.name = \"x\" }", "ORM656(1,22)")]
    [Arguments("update A a where a.id == 1 set { a.name = \"x\", a.other = 1 }", "ORM656(1,46)")]
    [Arguments("declare { drop entity A, drop entity B } run { todo }", "ORM656(1,24)")]
    [Arguments("declare { drop entity A } run { sql { SELECT 1; }, todo }", "ORM656(1,50)")]
    public async Task Reports_ORM656_for_comma_between_items_in_block(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    public async Task Recovers_after_comma_inside_declare_and_run_blocks()
    {
        var file = Parse(
            "declare { drop entity A, drop entity B } run { sql { SELECT 1; }, todo }"
        );

        await Assert.That(Places(file)).IsEqualTo("ORM656(1,24) ORM656(1,65)");
        var declare = (Declare)file.Statements.Single();
        await Assert.That(declare.Changes.Count).IsEqualTo(2);
        await Assert.That(declare.Run.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Entity_shape_does_not_steal_annotation_from_preceding_declaration_line()
    {
        const string text = """
            module app @schema("app")
            scalar Email extending String @max_length(200)
            entity User { id: Int @primary }

            module app @schema("app")
            @table("users")
            entity Account { id: Int @primary }
            """;

        var scanned = Goodb.SourceGeneration.Parsing.Types.FileDeclarations.Read(
            "schema/app.goql",
            text
        );

        var user = scanned.Named.Single(x => x.Name == "User");
        var account = scanned.Named.Single(x => x.Name == "Account");

        await Assert
            .That(user.Shape!.Replace('\u0001', ' '))
            .IsEqualTo("entity User { id : Int primary } ");

        await Assert
            .That(account.Shape!.Replace('\u0001', ' '))
            .IsEqualTo("table ( users ) entity Account { id : Int primary } ");
    }

    [Test]
    public async Task Recovers_at_line_boundary_when_a_change_is_broken()
    {
        var file = Parse(
            """
            alter entity Customer {
              add broken:
              drop phone
            }
            drop entity Legacy
            """
        );

        await Assert.That(file.Diagnostics).IsNotEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Leaves_sql_block_body_and_its_semicolons_untouched()
    {
        var file = Parse("sql {\n  CREATE INDEX idx ON a(b);\n  ANALYZE a;\n}");

        await Assert.That(Messages(file)).IsEmpty();
        var sql = (SqlBlock)file.Statements.Single();
        await Assert.That(sql.Body).IsEqualTo("\n  CREATE INDEX idx ON a(b);\n  ANALYZE a;\n");
    }

    [Test]
    public async Task Accepts_semicolon_alone_on_next_line_and_refuses_clause_continuation_after_it()
    {
        var file = Parse(
            """
            module app
            ;
            create entity Item {
              id: Int @primary
              ;
              a: Int
              b: Int
              rules {
                unique(a, b)
                ;
              }
            }
            ;
            insert Item i {
              i.id = 1
              ;
              i.a = 1
              i.b = 2
            }
            ;
            sql { SELECT 1; }
            ;
            """
        );

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(4);

        var continued = Parse(
            """
            module app
            delete Item i where i.id == 1
            ;
            && i.a == 2
            """
        );

        await Assert.That(continued.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task Comma_after_bodyless_alter_entity_or_session_in_declare_block_reports_ORM656()
    {
        var altered = Parse("declare { alter @table(\"t\") entity A, keep entity B } run { todo }");

        await Assert.That(Places(altered)).IsEqualTo("ORM656(1,37)");
        var declare = (Declare)altered.Statements.Single();
        await Assert.That(declare.Changes.Count).IsEqualTo(2);

        var session = Parse("declare { create session t: Int, keep entity B } run { todo }");

        await Assert.That(Places(session)).IsEqualTo("ORM656(1,32)");
    }

    [Test]
    public async Task Comma_after_function_in_declare_block_reports_ORM656_while_keeping_target_lists()
    {
        var createdFunction = Parse(
            "declare { create function f(x: Int): Int = \"f\", keep entity B } run { todo }"
        );

        await Assert.That(Places(createdFunction)).IsEqualTo("ORM656(1,47)");
        var createdDeclare = (Declare)createdFunction.Statements.Single();
        await Assert.That(createdDeclare.Changes.Count).IsEqualTo(2);

        var alteredFunction = Parse(
            "declare { alter function f(x: Int): Int = \"f\", keep entity B } run { todo }"
        );

        await Assert.That(Places(alteredFunction)).IsEqualTo("ORM656(1,46)");
        var alteredDeclare = (Declare)alteredFunction.Statements.Single();
        await Assert.That(alteredDeclare.Changes.Count).IsEqualTo(2);

        var multiTargetComma = Parse(
            "declare { create function f(x: Int): Int = postgres::\"f\", sqlite::\"f\", keep entity B } run { todo }"
        );

        await Assert.That(Places(multiTargetComma)).IsEqualTo("ORM656(1,70)");
        var multiCommaDeclare = (Declare)multiTargetComma.Statements.Single();
        await Assert.That(multiCommaDeclare.Changes.Count).IsEqualTo(2);

        var multiTargetValid = Parse(
            "declare { create function f(x: Int): Int = postgres::\"f\", sqlite::\"f\"\n keep entity B } run { todo }"
        );

        await Assert.That(Places(multiTargetValid)).IsEmpty();
        var multiValidDeclare = (Declare)multiTargetValid.Statements.Single();
        await Assert.That(multiValidDeclare.Changes.Count).IsEqualTo(2);

        var malformedSecondTarget = Parse(
            "declare { create function f(x: Int): Int = postgres::\"f\", sqlite::g } run { todo }"
        );

        var malformedIds = malformedSecondTarget.Diagnostics.Select(x => x.Descriptor.Id).ToList();

        await Assert.That(malformedIds).Contains("ORM230");
        await Assert.That(malformedIds).DoesNotContain("ORM656");
    }

    // Feature 103: the build writes the body where it is called, and the database has no such function.
    [Test]
    [Arguments("create")]
    [Arguments("alter")]
    public async Task A_function_with_a_body_is_refused_and_what_follows_is_read(string change)
    {
        var parsed = Parse(
            $"declare {{\n  {change} function f(x: Int) {{ x + 1 }}\n  keep entity B\n}} run {{ todo }}"
        );

        await Assert.That(parsed.Diagnostics.Count).IsEqualTo(1);
        await Assert.That(parsed.Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM370");
        await Assert.That(parsed.Diagnostics.Single().Message).Contains("body");
    }

    [Test]
    [Arguments("declare {\n  create function f(x:\n  keep entity B\n} run { todo }")]
    [Arguments("declare {\n  create function f():\n  keep entity B\n} run { todo }")]
    public async Task Unfinished_function_in_migration_does_not_swallow_following_keep_entity(
        string text
    )
    {
        var parsed = Parse(text);

        await Assert.That(parsed.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM230");
        var declare = parsed.Statements.OfType<Declare>().Single();
        await Assert.That(declare.Changes.OfType<KeepDeclaration>().Count()).IsEqualTo(1);
    }

    [Test]
    public async Task Foreign_key_in_migration_rules_and_alter_finishes_within_time_limit()
    {
        var inRules = await Task.Run(() =>
                Parse(
                    """
                    module app
                    create entity A {
                      id: Int @primary
                      b_id: Int

                      rules {
                        foreign key (b_id) references B
                        unique(b_id)
                      }
                    }
                    """
                )
            )
            .WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(inRules.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM105");
        await Assert
            .That(inRules.Diagnostics.Select(x => x.Descriptor.Id))
            .DoesNotContain("ORM230");

        var addFk = await Task.Run(() =>
                Parse(
                    """
                    module app
                    alter entity A {
                      add
                      foreign key (b_id) references B
                      drop y
                    }
                    """
                )
            )
            .WaitAsync(TimeSpan.FromSeconds(5));

        await Assert
            .That(addFk.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM105"]);
        var alteredAdd = addFk.Statements.OfType<AlterEntity>().Single();
        await Assert.That(alteredAdd.Changes.Count).IsEqualTo(1);

        var removeFk = await Task.Run(() =>
                Parse(
                    """
                    module app
                    alter entity A {
                      remove
                      foreign key (b_id) references B
                      drop y
                    }
                    """
                )
            )
            .WaitAsync(TimeSpan.FromSeconds(5));

        await Assert
            .That(removeFk.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM105"]);
        var alteredRemove = removeFk.Statements.OfType<AlterEntity>().Single();
        await Assert.That(alteredRemove.Changes.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("create\nbad")]
    [Arguments("alter\nbad")]
    [Arguments("without\nbad")]
    [Arguments("declare\nbad")]
    [Arguments("sql\nbad")]
    [Arguments("alter entity A {\n  add\n  @broken\n  drop y\n}")]
    [Arguments("alter entity A {\n  add\n  123\n  drop y\n}")]
    [Arguments("alter entity A {\n  add x:\n  drop y\n}")]
    [Arguments("alter entity A {\n  alter x:\n  drop y\n}")]
    public async Task Multiline_migration_skip_recovery_always_terminates_within_time_limit(
        string body
    )
    {
        var parsed = await Task.Run(() => Parse($"module app\n{body}\n"))
            .WaitAsync(TimeSpan.FromSeconds(5));

        await Assert.That(parsed.Diagnostics).IsNotEmpty();
    }

    [Test]
    public async Task Rules_block_starting_with_database_prefixed_rules_parses_cleanly()
    {
        var policyFile = Parse(
            """
            module app
            create entity Venue {
              id: Int @primary
              tenant_id: Uuid @default(session::tenant_id)
              rules {
                postgres::policy(tenant_id == session::tenant_id, force: true)
              }
            }
            """
        );

        await Assert.That(Messages(policyFile)).IsEmpty();
        var venue = policyFile.Statements.OfType<CreateEntity>().Single();
        await Assert.That(venue.Policies.Count).IsEqualTo(1);

        var otherRulesFile = Parse(
            """
            module app
            create entity Metric {
              id: Int @primary
              hits: Int
              total: Decimal
              rules {
                postgres::index(total, include: (hits))
                postgres::check("hits >= 0")
                sqlite::check("hits >= 0")
              }
            }
            """
        );

        await Assert.That(Messages(otherRulesFile)).IsEmpty();
        var metric = otherRulesFile.Statements.OfType<CreateEntity>().Single();
        await Assert.That(metric.Indexes.Count).IsEqualTo(1);
        await Assert.That(metric.Constraints.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments(
        "module app\ncreate entity Venue {\n  id: Int @primary\n  rules {\n    postgres::policy(id > 0)\npostgres::sql { SELECT 1; }",
        "PostgreSql"
    )]
    [Arguments(
        "module app\ncreate entity Venue {\n  id: Int @primary\nsqlite::sql { SELECT 1; }",
        "Sqlite"
    )]
    [Arguments(
        "module app\nalter entity Venue {\n  add name: String\npostgres::sql { SELECT 1; }",
        "PostgreSql"
    )]
    [Arguments(
        "module app\ncreate entity Venue {\n  id: Int @primary\n  items: List<record {\n    name: String\npostgres::sql { SELECT 1; }",
        "PostgreSql"
    )]
    [Arguments("module app\ncreate function f(x:\npostgres::sql { SELECT 1; }", "PostgreSql")]
    [Arguments(
        "module app\ncreate function f(x: Int): Int =\npostgres::sql { SELECT 1; }",
        "PostgreSql"
    )]
    [Arguments(
        "module app\ncreate function f(x: Int): Int = postgres::\"f\",\npostgres::sql { SELECT 1; }",
        "PostgreSql"
    )]
    [Arguments("module app\ncreate session tenant_id:\nsqlite::sql { SELECT 1; }", "Sqlite")]
    public async Task Unclosed_declaration_before_database_sql_block_recovers_the_sql_block(
        string text,
        string expectedDialects
    )
    {
        var parsed = Parse(text);

        var diagnosticIds = parsed.Diagnostics.Select(x => x.Descriptor.Id).ToList();

        await Assert.That(diagnosticIds).Contains("ORM230");
        await Assert.That(diagnosticIds).DoesNotContain("ORM622");
        await Assert.That(diagnosticIds).DoesNotContain("ORM620");

        var sql = parsed.Statements.OfType<SqlBlock>().Single();
        await Assert.That(sql.Dialects.ToString()).IsEqualTo(expectedDialects);
        await Assert.That(sql.Body).IsEqualTo(" SELECT 1; ");
    }

    [Test]
    public async Task Multiline_member_annotation_in_alter_entity_is_not_broken_by_following_change()
    {
        var file = Parse(
            """
            module app
            alter entity Customer {
              add email: String
                @unique
              drop phone
              add code: String
                @max_length(20)
              keep legacy
            }
            """
        );

        await Assert.That(Messages(file)).IsEmpty();
        var altered = file.Statements.OfType<AlterEntity>().Single();
        await Assert.That(altered.Changes.Count).IsEqualTo(4);

        var addedEmail = ((AddMember)altered.Changes[0]).Member.Parsed;
        var addedCode = ((AddMember)altered.Changes[2]).Member.Parsed;

        await Assert
            .That(((Goodb.SourceGeneration.Parsing.ValueMember)addedEmail).Property.Constraints)
            .IsNotEmpty();

        await Assert
            .That(((Goodb.SourceGeneration.Parsing.ValueMember)addedCode).Property.Constraints)
            .IsNotEmpty();
    }

    [Test]
    public async Task Todo_as_member_name_inside_multiline_rule_parentheses_parses_cleanly()
    {
        var file = Parse(
            """
            module app
            create entity Task {
              id: Int @primary
              group_id: Int
              todo: String
              rules {
                unique(
                  group_id,
                  todo
                )
              }
            }
            alter entity Task {
              add unique(
                id,
                todo
              )
            }
            """
        );

        await Assert.That(Messages(file)).IsEmpty();
        var created = file.Statements.OfType<CreateEntity>().Single();
        await Assert.That(created.Constraints.Count).IsEqualTo(1);
        var altered = file.Statements.OfType<AlterEntity>().Single();
        await Assert.That(altered.Changes.Count).IsEqualTo(1);

        var recovered = Parse(
            """
            module app
            create entity Task {
              id: Int @primary
            todo
            """
        );

        await Assert.That(recovered.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM230");
        await Assert.That(recovered.Statements.OfType<Todo>().Count()).IsEqualTo(1);
    }

    [Test]
    public async Task Multiline_extension_named_as_migration_keyword_parses_cleanly()
    {
        var created = Parse(
            """
            create postgres::extension
              update @schema("public")
            """
        );

        await Assert.That(Messages(created)).IsEmpty();
        await Assert.That(created.Statements.OfType<CreateExtension>().Count()).IsEqualTo(1);

        var dropped = Parse(
            """
            drop postgres::extension
              update
            drop entity A
            """
        );

        await Assert.That(Messages(dropped)).IsEmpty();
        await Assert.That(dropped.Statements.OfType<DropExtension>().Count()).IsEqualTo(1);
        await Assert.That(dropped.Statements.OfType<DropDeclaration>().Count()).IsEqualTo(1);
    }
}
