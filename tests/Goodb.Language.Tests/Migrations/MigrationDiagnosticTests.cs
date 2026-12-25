using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Parsing.Migrations;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Language.Tests.Migrations.ParsedMigrations;

namespace Goodb.Language.Tests.Migrations;

// Every error is told with its file, line and column, and the next one too.
public sealed class MigrationDiagnosticTests
{
    [Test]
    [Arguments("{}", "ORM230(1,1)")]
    [Arguments("}", "ORM230(1,1)")]
    [Arguments("crate entity A { x: Int; }", "ORM230(1,1)")]
    [Arguments("create entiti A { x: Int; }", "ORM230(1,8)")]
    [Arguments("create module a.b;", "ORM230(1,16)")]
    [Arguments("create entity A x: Int;", "ORM230(1,17)")]
    [Arguments("create entity A {", "ORM230(1,18)")]
    [Arguments("alter entity A {\n  add x: Int;\n  delte fax;\n}", "ORM230(3,3)")]
    [Arguments("alter entity A { add x Int; }", "ORM230(1,24)")]
    [Arguments("alter entity A { add x: ; }", "ORM230(1,25)")]
    [Arguments("alter entity A { add x: Int }", "ORM230(1,29)")]
    [Arguments("alter entity A { add x: Int = ; }", "ORM230(1,31)")]
    [Arguments("alter entity A { add x: Int = other; }", "ORM230(1,31)")]
    [Arguments("alter entity A { add x: Int = std::then(); }", "ORM230(1,36)")]
    [Arguments("alter entity A { add x: Set<B>; }", "ORM230(1,25)")]
    [Arguments("alter entity A { add x: int; }", "ORM003(1,25)")]
    [Arguments("alter entity A { add x: Int { constraint primary; } }", "ORM230(1,29)")]
    [Arguments("alter entity A { add; }", "ORM230(1,21)")]
    [Arguments("alter entity A { add @table(\"x\"); }", "ORM230(1,23)")]
    [Arguments("alter entity A { add @unique; }", "ORM036(1,23)")]
    [Arguments("alter entity A { @primary add x: Int; }", "ORM108(1,19)")]
    [Arguments("alter entity A { drop a.b; }", "ORM230(1,24)")]
    [Arguments("alter entity A { rename a b; }", "ORM230(1,27)")]
    [Arguments("alter entity A { remove unique(a); }", "ORM230(1,25)")]
    [Arguments("alter entity A { remove @unique; }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove @primary(a, name: \"n\"); }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove @check(a > 0); }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove @table(\"t\"); }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove @max(1); }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove constraint old; }", "ORM230(1,36)")]
    [Arguments("alter @unique(a) entity A;", "ORM230(1,8)")]
    [Arguments("alter @max(1) entity A;", "ORM036(1,8)")]
    [Arguments("alter module m { drop x; }", "ORM230(1,18)")]
    [Arguments("alter module m {}", "ORM230(1,17)")]
    [Arguments("alter @schema(\"s\") module m { remove @schema; }", "ORM230(1,27)")]
    [Arguments("alter @table(\"t\") entity A { drop x; remove @table; }", "ORM230(1,26)")]
    [Arguments("alter @table(schema: \"s\") entity A { remove @table; }", "ORM230(1,34)")]
    [Arguments("@table(\"x\") drop entity A;", "ORM108(1,2)")]
    [Arguments("@table(\"x\") alter entity A;", "ORM108(1,2)")]
    [Arguments("rename entity A B;", "ORM230(1,17)")]
    [Arguments("rename table A to B;", "ORM230(1,8)")]
    [Arguments("drop A;", "ORM230(1,6)")]
    [Arguments("drop entity;", "ORM230(1,12)")]
    [Arguments("insert Role r { r.id = 1 }", "ORM230(1,1)")]
    [Arguments("update C c where c.phone is null set { c.phone = \"\" }", "ORM230(1,1)")]
    [Arguments("delete Role r where r.name == \"guest\";", "ORM230(1,1)")]
    [Arguments("declare { sql { } } run { }", "ORM230(1,11)")]
    [Arguments("declare { declare { } run { } } run { }", "ORM230(1,11)")]
    [Arguments("declare { } run { drop entity A; }", "ORM230(1,19)")]
    [Arguments("declare { } sql { }", "ORM230(1,13)")]
    [Arguments("sql(mysql) { SELECT 1 }", "ORM230(1,5)")]
    [Arguments("sql() { }", "ORM230(1,5)")]
    [Arguments("sql(sqlite, sqlite) { }", "ORM230(1,13)")]
    [Arguments("sql(sqlite postgres) { }", "ORM230(1,12)")]
    [Arguments("sql SELECT 1;", "ORM230(1,5)")]
    [Arguments("sql postgres { SELECT '}' }", "ORM230(1,5)")]
    [Arguments("sql(postgres { SELECT '}' }", "ORM230(1,14)")]
    [Arguments("module app;\nwithout transaction;", "ORM230(2,1)")]
    [Arguments("without foreign keys;", "ORM230(1,9)")]
    [Arguments("-- not a comment\n", "ORM230(1,1)")]
    [Arguments("module app; /* a\n */ delte", "ORM230(2,5)")]
    [Arguments("module app;\n/* open\ndrop entity A;", "ORM230(2,1)")]
    [Arguments("sql {\r  SELECT '\u2028';  COMMIT; }", "ORM238(3,5)")]
    public async Task Says_what_is_wrong_and_where(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    [Arguments("create entity A { x: Int; }", true)]
    [Arguments("create entity A { x: Int; y: int; }", false)]
    [Arguments("create entity A { x: Int; }\nsql { SELECT 1", false)]
    public async Task Says_whether_the_tree_is_the_whole_file(string text, bool isValid)
    {
        await Assert.That(Parse(text).IsValid).IsEqualTo(isValid);
    }

    // A number that C# cannot read is said by the parser of units for a schema, which no migration goes through.
    [Test]
    [Arguments("alter entity A { add x: Decimal = 5.; }", "ORM230(1,35)")]
    [Arguments("alter entity A { add x: Decimal = -5.; }", "ORM230(1,36)")]
    [Arguments("alter entity A { add @max(5.) x: Decimal; }", "ORM230(1,27)")]
    [Arguments("alter entity A { add @default(5.) x: Decimal; }", "ORM230(1,31)")]
    [Arguments("alter entity A { add @check(x > 5.); }", "ORM230(1,33)")]
    public async Task Refuses_a_number_that_is_none(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    // A missing ';' or a member that is not one hides nothing that follows it.
    [Test]
    [Arguments("drop entity A sql { SELECT '}' }\ndrop;", "ORM230(1,15) ORM230(2,5)")]
    [Arguments(
        "drop entity A sql(postgres) { SELECT $$ \" $$ }\ndrop;",
        "ORM230(1,15) ORM230(2,5)"
    )]
    [Arguments("alter entity A { add a: Int add b: int; }", "ORM230(1,29) ORM003(1,36)")]
    [Arguments("alter entity A { keep a remove x; }", "ORM230(1,25) ORM230(1,32)")]
    [Arguments("create entity A { a: Int b: int; }", "ORM230(1,26) ORM003(1,29)")]
    [Arguments("create entity A { b { c: Int; } d: int; }", "ORM230(1,21) ORM003(1,36)")]
    [Arguments("create entity A { b: { c: Int; } d: int; }", "ORM230(1,22) ORM003(1,37)")]
    [Arguments("alter entity A { add b { c: Int; }; add d: int; }", "ORM230(1,24) ORM003(1,44)")]
    // An annotation after the type is one mistake; on a line of its own it starts what comes next.
    [Arguments("alter entity A { add a: Int @unique; }", "ORM230(1,29)")]
    [Arguments("create entity A { a: Int @unique; }", "ORM230(1,26)")]
    [Arguments("create entity A {\n  a: Int\n  @unique b: int;\n}", "ORM230(3,3) ORM003(3,14)")]
    public async Task Goes_on_after_what_could_not_be_read(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    [Test]
    public async Task Says_what_was_expected_and_what_was_found()
    {
        var file = Parse("alter entity A {\n  delte fax;\n}");

        await Assert
            .That(Messages(file))
            .IsEqualTo(
                "expected 'add', 'alter', 'restore', 'rename', 'keep', 'drop' or 'remove' but found 'delte'"
            );
        await Assert.That(file.Diagnostics[0].Location!.FilePath).IsEqualTo(ParsedMigrations.Path);
    }

    [Test]
    public async Task Gives_the_advice_of_sql_for_data_statements()
    {
        var file = Parse("delete Role r where r.name == \"guest\";");

        await Assert.That(Messages(file)).Contains("sql {");
    }

    // What the parser of expressions says about a '@check' is ORM230 here too.
    [Test]
    public async Task Numbers_a_syntax_error_of_a_shared_parser_as_one_of_a_migration()
    {
        var file = Parse("alter entity A { add @check(a >); }\ntodo");

        await Assert
            .That(file.Diagnostics.Select(x => x.Descriptor.Id).Distinct().Single())
            .IsEqualTo("ORM230");
        await Assert.That(file.Diagnostics.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("drop entity A\ndrop entity B;\ndrop C;", "ORM230(2,1) ORM230(3,6)", 1)]
    [Arguments("crate entity A { x: Int; };\ndrop D;\ntodo;", "ORM230(1,1) ORM230(2,6)", 1)]
    [Arguments(
        "alter entity A { delte x; drop y y; }\nfoo;",
        "ORM230(1,18) ORM230(1,34) ORM230(2,1)",
        1
    )]
    [Arguments("alter entity A { add x Int; keep y; add z: ; }", "ORM230(1,24) ORM230(1,44)", 1)]
    [Arguments(
        "create entity A { id Int; @unique(a) ; y: Int; }\ndrop;",
        "ORM230(1,22) ORM230(1,38) ORM230(2,5)",
        1
    )]
    [Arguments(
        "delete R r where r.x == 1;\ninsert R r { r.x = 1 }\ntodo;",
        "ORM230(1,1) ORM230(2,1)",
        1
    )]
    [Arguments("sql { SELECT $$ } $$; }\ndrop;", "ORM238(1,1) ORM230(2,5)", 1)]
    [Arguments("sql { COMMIT; }\ndrop;", "ORM238(1,7) ORM230(2,5)", 1)]
    public async Task Tells_two_mistakes_in_one_run(string text, string places, int read)
    {
        var file = Parse(text);

        await Assert.That(Places(file)).IsEqualTo(places);
        await Assert.That(file.Statements.Count).IsGreaterThanOrEqualTo(read);
    }

    [Test]
    [Arguments("without transaction;\nmodule app;", "ORM247(2,1)")]
    [Arguments("without transaction;\ndrop entity A;", "ORM247(2,1)")]
    [Arguments("without transaction;\ntodo;", "ORM247(2,1)")]
    [Arguments("without transaction;\nsql { SELECT 1; SELECT 2 }", "ORM247(2,1)")]
    [Arguments("without transaction;\nsql { -- nothing\n }", "ORM247(2,1)")]
    [Arguments("without transaction;\nsql { SELECT ';'; -- ;\n }\nsql { SELECT 1 }", "")]
    [Arguments("sql { SELECT 1; SELECT 2 }", "")]
    public async Task Holds_one_statement_a_block_without_a_transaction(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }
}
