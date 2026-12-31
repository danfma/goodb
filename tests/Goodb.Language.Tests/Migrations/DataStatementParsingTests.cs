using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// 031, "Data statements": 'insert', 'update' and 'delete' as a mutation writes them.
public sealed class DataStatementParsingTests
{
    [Test]
    public async Task Reads_each_statement_and_what_follows_it()
    {
        var file = Parse(
            """
            module app
            insert Role r { r.id = 1; r.name = "admin" }
            insert Role r matched by r.id { r.id = 2; r.name = "guest" } else discard
            update Role r where r.name == "admin" set { r.name = "root" }
            update Role r where r.id == 2 set { r.name = "g" }
            delete Role r where r.name == "g"
            sql { SELECT 1; }
            """
        );

        await Assert.That(Messages(file)).IsEqualTo(string.Empty);

        await Assert
            .That(Kinds(file))
            .IsEqualTo(
                "ModuleScope,DataStatement,DataStatement,DataStatement,DataStatement,DataStatement,SqlBlock"
            );

        var kinds = file.Statements.OfType<DataStatement>().Select(x => x.Command.Kind);

        await Assert.That(string.Join(",", kinds)).IsEqualTo("Insert,Insert,Update,Update,Delete");
    }

    [Test]
    [Arguments("delete Role r", "ORM230(1,14)")]
    [Arguments("update Role r set { r.name = \"a\" }", "ORM230(1,15)")]
    [Arguments("delete Role r where r.id == 1 drop entity Role", "ORM655(1,30)")]
    [Arguments("insert Role { id = 1 }", "ORM239(1,13)")]
    [Arguments(
        "update Role r where r.id == 1 set { r.name = (from p in Role select p.name) ?? r.name }",
        "ORM239(1,47)"
    )]
    [Arguments("insert Role r { r.id = 1 } returning r", "ORM239(1,28)")]
    [Arguments("delete Role r where r.id == 1 returning r.id", "ORM239(1,31)")]
    [Arguments("declare { insert Role r { r.id = 1 } } run { }", "ORM230(1,11)")]
    public async Task Says_what_is_wrong_and_where(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    public async Task Goes_on_after_a_statement_it_cannot_read()
    {
        var file = Parse(
            """
            module app
            update Role r set { r.name = "a" }
            delete Role r where r.id == ;
            insert Role r { r.id = 1 } returning r
            create entity A { id: Int @primary }
            """
        );

        await Assert.That(Places(file)).IsEqualTo("ORM230(2,15) ORM230(3,29) ORM239(4,28)");
        await Assert.That(Kinds(file)).IsEqualTo("ModuleScope,CreateEntity");
    }

    [Test]
    public async Task A_migration_without_a_transaction_holds_none()
    {
        var file = Parse("without transaction\ndelete Role r where r.id == 1");

        await Assert.That(Places(file)).IsEqualTo("ORM247(2,1)");
    }
}
