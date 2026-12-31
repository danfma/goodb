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
    // Another file may have created a function of the same name, and 'std.' is right with it and without it (105).
    [Test]
    public async Task A_removed_form_is_told_with_the_function_of_the_language_and_no_other()
    {
        var file = Parse(
            "update A a where a.x.Trim().ToLower() == \"b\" set { a.at = std::now() }"
        );
        var said = string.Join("\n", file.Diagnostics.Select(x => x.Message));

        await Assert.That(said).Contains("write 'std.lower(std.trim(a.x))'");
        await Assert.That(said).Contains("write 'std.now()'");
    }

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
    [Arguments("alter entity A { add x: Int = ; }", "ORM230(1,31)")]
    [Arguments("alter entity A { add x: Int = other; }", "ORM230(1,31)")]
    [Arguments("alter entity A { add x: Int = std.then(); }", "ORM065(1,31)")]
    [Arguments("alter entity A { add x: Set<B>; }", "ORM230(1,25)")]
    [Arguments("alter entity A { add x: int; }", "ORM003(1,25)")]
    [Arguments("alter entity A { add x: Int { constraint primary; } }", "ORM230(1,29)")]
    [Arguments("alter entity A { add; }", "ORM230(1,21)")]
    [Arguments("alter entity A { add @table(\"x\"); }", "ORM230(1,23)")]
    [Arguments("alter entity A { add unique; }", "ORM036(1,22)")]
    [Arguments("alter entity A { @primary add x: Int; }", "ORM108(1,19)")]
    [Arguments("alter entity A { drop a.b; }", "ORM230(1,24)")]
    [Arguments("alter entity A { rename a b; }", "ORM230(1,27)")]
    [Arguments("alter entity A { remove foo(a); }", "ORM230(1,25)")]
    [Arguments("alter entity A { remove unique; }", "ORM230(1,25)")]
    [Arguments("alter entity A { remove primary(a, name: \"n\"); }", "ORM230(1,25)")]
    [Arguments("alter entity A { remove check(a > 0); }", "ORM230(1,25)")]
    [Arguments("alter entity A { remove @table(\"t\"); }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove @max(1); }", "ORM230(1,26)")]
    [Arguments("alter entity A { remove constraint old; }", "ORM230(1,36)")]
    [Arguments("alter @unique(a) entity A;", "ORM230(1,8)")]
    [Arguments("alter @max(1) entity A;", "ORM036(1,8)")]
    [Arguments("alter module m { drop x; }", "ORM230(1,18)")]
    [Arguments("alter module m {}", "ORM230(1,17)")]
    [Arguments("alter module m @schema(\"s\") { remove @schema; }", "ORM230(1,14)")]
    [Arguments("alter @table(\"t\") entity A { drop x; remove @table; }", "ORM230(1,26)")]
    [Arguments("alter @table(schema: \"s\") entity A { remove @table; }", "ORM230(1,34)")]
    [Arguments("@table(\"x\") drop entity A;", "ORM108(1,2)")]
    [Arguments("@table(\"x\") alter entity A;", "ORM108(1,2)")]
    [Arguments("rename entity A B;", "ORM230(1,17)")]
    [Arguments("rename table A to B;", "ORM230(1,8)")]
    [Arguments("drop A;", "ORM230(1,6)")]
    [Arguments("drop entity;", "ORM230(1,12)")]
    [Arguments("declare { sql { } } run { }", "ORM230(1,11)")]
    [Arguments("declare { declare { } run { } } run { }", "ORM230(1,11)")]
    [Arguments("declare { } run { drop entity A; }", "ORM230(1,19)")]
    [Arguments("declare { } sql { }", "ORM230(1,13)")]
    [Arguments("sql SELECT 1;", "ORM230(1,5)")]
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

    // 'alter entity' has no 'rules' block, so the example of the message names no place.
    [Test]
    [Arguments(
        "add check(amount > 0, language: \"sql\", name: \"c\");",
        "check(\"length(code) = 11\", language: \"sql\", name: \"code_length\")"
    )]
    [Arguments(
        "add index(code, where: amount > 0, language: \"sql\", name: \"c\");",
        "index(code, where: \"deleted_at IS NULL\", language: \"sql\", name: \"ix_code\")"
    )]
    public async Task Sql_without_quotes_in_alter_entity_shows_a_rule_that_can_be_written_there(
        string change,
        string example
    )
    {
        var diagnostic = Parse($"alter entity A {{ {change} }}").Diagnostics.Single();

        await Assert.That(diagnostic.Descriptor.Id).IsEqualTo("ORM501");
        await Assert.That(diagnostic.Message).EndsWith($"as in {example}");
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
    [Arguments("alter entity A { add x: Decimal @max(5.); }", "ORM230(1,38)")]
    [Arguments("alter entity A { add x: Decimal @default(5.); }", "ORM230(1,42)")]
    [Arguments("alter entity A { add check(x > 5.); }", "ORM230(1,32)")]
    public async Task Refuses_a_number_that_is_none(string text, string places)
    {
        await Assert.That(Places(Parse(text))).IsEqualTo(places);
    }

    // Two items on one line without ';' report ORM655 between them, and what follows is still read.
    [Test]
    [Arguments("drop entity A sql { SELECT '}' }\ndrop;", "ORM655(1,14) ORM230(2,5)")]
    [Arguments(
        "drop entity A postgres::sql { SELECT $$ \" $$ }\ndrop;",
        "ORM655(1,14) ORM230(2,5)"
    )]
    [Arguments("alter entity A { add a: Int add b: int; }", "ORM655(1,28) ORM003(1,36)")]
    [Arguments("alter entity A { keep a remove x; }", "ORM655(1,24) ORM230(1,32)")]
    [Arguments("create entity A { a: Int b: int; }", "ORM655(1,25) ORM003(1,29)")]
    [Arguments("create entity A { b { c: Int; } d: int; }", "ORM230(1,21) ORM003(1,36)")]
    [Arguments("create entity A { b: { c: Int; } d: int; }", "ORM230(1,22) ORM003(1,37)")]
    [Arguments("alter entity A { add b { c: Int; }; add d: int; }", "ORM230(1,24) ORM003(1,44)")]
    // Rule 5: '@unique' on the next line continues 'a: Int', so 'b: int;' on the same line needs ';'.
    [Arguments("create entity A {\n  a: Int\n  @unique b: int;\n}", "ORM655(3,10) ORM003(3,14)")]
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
                "expected 'add', 'adopt', 'alter', 'restore', 'rename', 'keep', 'drop' or 'remove' but found 'delte'"
            );
        await Assert.That(file.Diagnostics[0].Location!.FilePath).IsEqualTo(ParsedMigrations.Path);
    }

    // What the parser of expressions says about a '@check' is ORM230 here too.
    [Test]
    public async Task Numbers_a_syntax_error_of_a_shared_parser_as_one_of_a_migration()
    {
        var file = Parse("alter entity A { add check(a >); }\ndrop");

        await Assert
            .That(file.Diagnostics.Select(x => x.Descriptor.Id).Distinct().Single())
            .IsEqualTo("ORM230");
        await Assert.That(file.Diagnostics.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("drop entity A drop entity B;\ndrop C;", "ORM655(1,14) ORM230(2,6)", 2)]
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
        "delete R r;\ninsert R r { r.x = 1 } returning r;\ntodo;",
        "ORM230(1,11) ORM239(2,24)",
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
