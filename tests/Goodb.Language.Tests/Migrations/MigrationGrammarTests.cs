using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// Each production of the grammar of spec 031.
public sealed class MigrationGrammarTests
{
    [Test]
    [Arguments("module app;", "ModuleScope")]
    [Arguments("create module app;", "CreateModule")]
    [Arguments("create module sales @schema(\"public\");", "CreateModule")]
    [Arguments("create entity Customer { id: Int @primary; }", "CreateEntity")]
    [Arguments("create entity app.Customer { };", "CreateEntity")]
    [Arguments("alter module sales;", "AlterModule")]
    [Arguments("alter module sales @schema(\"shop\");", "AlterModule")]
    [Arguments("alter module sales { remove @schema; }", "AlterModule")]
    [Arguments("alter module sales { remove @schema; };", "AlterModule")]
    [Arguments("alter @table(\"tb_customer\") entity Customer;", "AlterEntity")]
    [Arguments("alter entity Customer { }", "AlterEntity")]
    [Arguments("alter entity Customer { };", "AlterEntity")]
    [Arguments("rename module sales to commerce;", "RenameModule")]
    [Arguments("rename entity app.Note to sales.Note;", "RenameEntity")]
    [Arguments("keep module legacy;", "KeepDeclaration")]
    [Arguments("keep entity Coupon;", "KeepDeclaration")]
    [Arguments("restore entity Coupon;", "RestoreDeclaration")]
    [Arguments("restore module legacy;", "RestoreDeclaration")]
    [Arguments("drop entity Coupon;", "DropDeclaration")]
    [Arguments("drop module legacy;", "DropDeclaration")]
    [Arguments("declare { drop entity A; } run { }", "Declare")]
    [Arguments("declare { } run { todo; };", "Declare")]
    [Arguments("sql { SELECT 1; }", "SqlBlock")]
    [Arguments("sqlite::sql { SELECT 1 };", "SqlBlock")]
    [Arguments("todo;", "Todo")]
    [Arguments("", "")]
    [Arguments("# nothing\n// at all\n", "")]
    public async Task Reads_each_statement(string text, string kinds)
    {
        var file = Parse(text);

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(Kinds(file)).IsEqualTo(kinds);
    }

    [Test]
    public async Task Reads_the_names_and_the_kind_of_what_is_renamed_and_disposed_of()
    {
        var file = Parse("rename entity app.Note to sales.Memo;\nkeep module legacy;");

        var rename = (RenameEntity)file.Statements[0];
        var keep = (KeepDeclaration)file.Statements[1];

        await Assert.That($"{rename.From.Module}.{rename.From.Name}").IsEqualTo("app.Note");
        await Assert.That($"{rename.To.Module}.{rename.To.Name}").IsEqualTo("sales.Memo");
        await Assert.That(keep.Kind).IsEqualTo(DeclarationKind.Module);
        await Assert.That(keep.Name.Name).IsEqualTo("legacy");
    }

    [Test]
    public async Task Reads_without_transaction_at_the_start()
    {
        var file = Parse("# indexes\nwithout transaction;\nsql { SELECT 1; }");

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(file.WithoutTransaction).IsTrue();
        await Assert.That(Parse("sql { SELECT 1; }").WithoutTransaction).IsFalse();
    }

    [Test]
    public async Task Reads_what_stands_over_a_created_entity_and_its_members()
    {
        var file = Parse(
            """
            create @table("tb", schema: "shop") entity Customer {
              id: Long @primary @generated;
              email: String @column("e_mail") @unique;
              status: String @default("open");
              a: Int = 0;
              b: Int?;
              referrer: Customer?;
              author: User @column("author_ref");

              rules {
                unique(a, b);
                check(a > 0 && b > 0, name: "positive");
              }
            }
            """
        );

        var entity = (CreateEntity)file.Statements.Single();
        var members = entity.Members.ToList();

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(entity.Table).IsEqualTo("tb");
        await Assert.That(entity.Schema).IsEqualTo("shop");
        await Assert
            .That(string.Join(",", entity.Constraints.Select(x => x.Kind)))
            .IsEqualTo("Unique,Check");
        await Assert.That(entity.Constraints[1].SqlName).IsEqualTo("positive");
        await Assert
            .That(string.Join(",", members.Select(x => x.Name)))
            .IsEqualTo("id,email,status,a,b,referrer,author");
        await Assert.That(Value(members[0]).IsGenerated).IsTrue();
        await Assert.That(Value(members[1]).NameOverride).IsEqualTo("e_mail");
        await Assert.That(Value(members[2]).Default!.Text).IsEqualTo("open");
        await Assert.That(Value(members[4]).IsNullable).IsTrue();
        await Assert.That(Reference(members[5]).TargetEntity).IsEqualTo("Customer");
        await Assert.That(Reference(members[5]).IsRequired).IsFalse();
        await Assert.That(Reference(members[6]).NameOverride).IsEqualTo("author_ref");
    }

    [Test]
    public async Task Reads_each_change_of_an_entity()
    {
        var file = Parse(
            """
            alter entity Customer {
              add phone: String?;
              alter phone: String? @max_length(80);
              restore notes: String = "";
              rename mail to email;
              keep notes;
              drop fax;
              add primary(a);
              add unique(customer, number);
              add check(issued_at <= due_at, name: "invoice_dates");
              remove unique(customer, number, name: "u");
              remove primary(a);
              remove check(name: "invoice_dates");
              remove @table;
              remove constraint "invoice_old_key";
            }
            """
        );

        var changes = ((AlterEntity)file.Statements.Single()).Changes.ToList();

        await Assert.That(Messages(file)).IsEmpty();
        await Assert
            .That(string.Join(",", changes.Select(x => x.GetType().Name)))
            .IsEqualTo(
                "AddMember,AlterMember,RestoreMember,RenameMember,KeepMember,DropMember,AddEntityAnnotation,"
                    + "AddEntityAnnotation,AddEntityAnnotation,RemoveUnique,RemovePrimary,RemoveCheck,RemoveTable,"
                    + "RemoveConstraintByName"
            );

        var unique = (RemoveUnique)changes[9];

        await Assert
            .That(string.Join(",", unique.Members.Select(x => x.Name)))
            .IsEqualTo("customer,number");
        await Assert.That(unique.Name).IsEqualTo("u");
        await Assert.That(((RemoveCheck)changes[11]).Name).IsEqualTo("invoice_dates");
        await Assert.That(((RemoveConstraintByName)changes[13]).Name).IsEqualTo("invoice_old_key");
        await Assert.That(((RenameMember)changes[3]).To.Name).IsEqualTo("email");
    }

    [Test]
    [Arguments("\"\"", "", true, false)]
    [Arguments("\"a \\\"b\\\"\"", "a \"b\"", true, false)]
    [Arguments("42", "42", false, false)]
    [Arguments("-1.5", "-1.5", false, false)]
    [Arguments("true", "true", false, false)]
    [Arguments("false", "false", false, false)]
    [Arguments("\"todo\"", "todo", true, false)]
    [Arguments("std::now()", "std::now()", false, true)]
    public async Task Reads_each_value_for_existing_rows(
        string written,
        string value,
        bool isString,
        bool isNow
    )
    {
        var file = Parse($"alter entity A {{ add x: String = {written}; }}");
        var add = (AddMember)((AlterEntity)file.Statements.Single()).Changes.Single();
        var given = ((GivenFill)add.Member.Fill!).Value;

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(given.Text).IsEqualTo(value);
        await Assert.That(given.IsString).IsEqualTo(isString);
        await Assert.That(given.IsNow).IsEqualTo(isNow);
    }

    // A migration knows no function of the schema (042) and has no session, and the rows that exist are no default.
    [Test]
    [Arguments("fold(\"a\")")]
    [Arguments("app::fold(\"a\")")]
    [Arguments("session::code")]
    public async Task Takes_no_call_of_a_function_of_the_database_for_existing_rows(string written)
    {
        var file = Parse($"alter entity A {{ add x: String = {written}; }}");

        await Assert.That(Messages(file)).Contains("a literal, 'std::now()' or 'todo'");
        await Assert.That(Messages(file)).DoesNotContain("@default");
    }

    [Test]
    public async Task Reads_a_value_that_is_still_to_be_decided()
    {
        var file = Parse("alter entity A { add x: String = todo; }");
        var add = (AddMember)((AlterEntity)file.Statements.Single()).Changes.Single();

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(add.Member.Fill).IsTypeOf<UndecidedFill>();
        await Assert.That(Start(add.Member.Fill!.Location)).IsEqualTo("1,34");
    }

    // A scalar and its member may each give a constraint of one kind, written out side by side.
    [Test]
    public async Task Takes_a_constraint_repeated_on_a_member()
    {
        var file = Parse("create entity A { total: Decimal @min(0) @min(10, name: \"floor\"); }");
        var member = ((CreateEntity)file.Statements.Single()).Members.Single();

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(Value(member).Constraints.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Still_refuses_a_column_said_twice()
    {
        var file = Parse("create entity A { x: Int @column(\"a\") @column(\"b\"); }");

        await Assert.That(Places(file)).IsEqualTo("ORM107(1,40)");
    }

    // Every word of the language is contextual.
    [Test]
    public async Task Takes_the_words_of_the_language_as_names()
    {
        var file = Parse(
            """
            create entity sql {
              sql: String;
              keep: Int;
              to: Int;
              drop: Int;
              todo: Int;
              module: Int;
              constraint: Int;
              without: Int;
            }
            alter entity sql {
              rename to to rename;
              keep keep;
              drop remove;
              add add: Int;
              alter alter: Int;
            }
            rename entity to to entity;
            drop entity sql;
            keep entity entity;
            module sql;
            """
        );

        await Assert.That(Messages(file)).IsEmpty();
        await Assert.That(((CreateEntity)file.Statements[0]).Members.Count).IsEqualTo(8);
        await Assert.That(((AlterEntity)file.Statements[1]).Changes.Count).IsEqualTo(5);
    }

    [Test]
    public async Task Gives_each_part_its_place()
    {
        var file = Parse(
            "module app;\nalter entity Customer {\n  add phone: String = \"\";\n  rename a to b;\n  remove unique(x);\n}\nsql {\n  SELECT 1;\n}"
        );

        var alter = (AlterEntity)file.Statements[1];
        var add = (AddMember)alter.Changes[0];
        var rename = (RenameMember)alter.Changes[1];
        var remove = (RemoveUnique)alter.Changes[2];
        var sql = (SqlBlock)file.Statements[2];

        await Assert.That(Start(file.Statements[0].Location)).IsEqualTo("1,1");
        await Assert
            .That(Start(((ModuleScope)file.Statements[0]).Module.Location))
            .IsEqualTo("1,8");
        await Assert.That(Start(alter.Location)).IsEqualTo("2,1");
        await Assert.That(Start(alter.Entity.Location)).IsEqualTo("2,14");
        await Assert.That(Start(add.Location)).IsEqualTo("3,3");
        await Assert.That(Start(Value(add.Member).NameLocation!)).IsEqualTo("3,7");
        await Assert.That(Start(add.Member.Fill!.Location)).IsEqualTo("3,23");
        await Assert.That(Start(rename.From.Location)).IsEqualTo("4,10");
        await Assert.That(Start(rename.To.Location)).IsEqualTo("4,15");
        await Assert.That(Start(remove.Members[0].Location)).IsEqualTo("5,17");
        await Assert.That(Start(sql.Location)).IsEqualTo("7,1");
        await Assert.That(Start(sql.BodyLocation)).IsEqualTo("7,6");
        await Assert.That(sql.BodyLocation.LineSpan.End.Line).IsEqualTo(8);
        // Up to the '}', which is not part of it.
        await Assert.That(sql.BodyLocation.LineSpan.End.Character).IsEqualTo(0);
        await Assert.That(sql.BodyLocation.TextSpan.Length).IsEqualTo(sql.Body.Length);
        await Assert.That(sql.Body).IsEqualTo("\n  SELECT 1;\n");
    }

    [Test]
    public async Task Reads_the_databases_of_a_sql_block()
    {
        var file = Parse("sql {a} postgres::sql {b} sqlite::sql {c} sql {d}");

        await Assert.That(Messages(file)).IsEmpty();
        await Assert
            .That(
                string.Join(
                    ";",
                    file.Statements.Cast<SqlBlock>().Select(x => $"{x.Body}={(int)x.Dialects}")
                )
            )
            .IsEqualTo("a=3;b=1;c=2;d=3");
    }

    private static PropertyModel Value(MigrationMember member) =>
        ((ValueMember)member.Parsed).Property;

    private static ReferenceModel Reference(MigrationMember member) =>
        ((ReferenceMember)member.Parsed).Reference;

    private static string Start(SourceGeneration.Diagnostics.LocationInfo location) =>
        $"{location.LineSpan.Start.Line + 1},{location.LineSpan.Start.Character + 1}";
}
