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
            "module app; drop entity A; alter entity B { add x: Int; drop y } sql { SELECT 1; }"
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
    public async Task Reports_ORM655_between_two_items_on_one_line(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    [Arguments("create entity A { id: Int @primary, name: String }", "ORM656(1,35)")]
    [Arguments("alter entity A { add x: Int, drop y }", "ORM656(1,28)")]
    [Arguments(
        "create entity A {\n  id: Int @primary\n  a: Int\n  b: Int\n  rules {\n    unique(a, b),\n    check(a > 0)\n  }\n}",
        "ORM656(6,17)"
    )]
    public async Task Reports_ORM656_for_comma_between_items_in_block(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    public async Task Leaves_sql_block_body_and_its_semicolons_untouched()
    {
        var file = Parse("sql {\n  CREATE INDEX idx ON a(b);\n  ANALYZE a;\n}");

        await Assert.That(Messages(file)).IsEmpty();
        var sql = (SqlBlock)file.Statements.Single();
        await Assert.That(sql.Body).IsEqualTo("\n  CREATE INDEX idx ON a(b);\n  ANALYZE a;\n");
    }
}
