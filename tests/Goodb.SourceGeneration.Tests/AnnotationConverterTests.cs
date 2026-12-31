using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 028: tooling/convert-annotations rewrites the forms that annotations replaced. Run as the program its users run.
public sealed class AnnotationConverterTests
{
    private const string UnnamedCheckEntity =
        "@check(price > 0)\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n";

    private const string Verbatim =
        "<Project><PropertyGroup><GoodbNamingConvention>verbatim</GoodbNamingConvention></PropertyGroup></Project>";

    private const string SnakeCase =
        "<Project><PropertyGroup><GoodbNamingConvention>snake_case</GoodbNamingConvention></PropertyGroup></Project>";

    [Test]
    [Arguments("a: String @length(8);", "a: String @length(8, 8)")]
    [Arguments("a: String @length( 8 );", "a: String @length( 8, 8 )")]
    [Arguments("a: String @length(8, name: \"x\");", "a: String @length(8, 8, name: \"x\")")]
    [Arguments("a: String @length(1, 8);", "a: String @length(1, 8)")]
    [Arguments("a: String @max_length(8);", "a: String @max_length(8)")]
    public async Task Writes_a_length_of_one_number_as_one_of_two(string old, string expected)
    {
        var (_, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    [Arguments("p: optional String", "p: String? = null")]
    [Arguments("p: optional String?", "p: String? = null")]
    [Arguments("p: optional  shop.Venue , n: Int", "p: shop.Venue? = null , n: Int")]
    [Arguments("a: Int, p: optional List<Int>", "a: Int, p: List<Int>? = null")]
    [Arguments("p: optional Seat by (row, code)", "p: Seat? by (row, code) = null")]
    [Arguments("p: optional Seat? by (row, code)", "p: Seat? by (row, code) = null")]
    [Arguments("p: optional Int, q: optional Int", "p: Int? = null, q: Int? = null")]
    [Arguments("optional: Int, p: Int?", "optional: Int, p: Int?")]
    public async Task Writes_an_optional_parameter_of_a_query_with_its_default(
        string old,
        string expected
    )
    {
        const string rest = " {\n  from v in Venue\n  select v\n}\n";

        var (_, schema) = Convert("units.goql", $"query q({old}){rest}");
        var (_, again) = Convert("units.goql", schema);
        var (_, code) = Convert("Tests.cs", $"var x = \"query q({old}) {{ select 1 }}\";");
        var (_, guide) = Convert("guide.md", $"```goql\nquery q({old}){rest}```\n");

        await Assert.That(schema).IsEqualTo($"query q({expected}){rest}");
        await Assert.That(again).IsEqualTo(schema);
        await Assert.That(code).IsEqualTo($"var x = \"query q({expected}) {{ select 1 }}\";");
        await Assert.That(guide).IsEqualTo($"```goql\nquery q({expected}){rest}```\n");
    }

    [Test]
    public async Task Leaves_an_optional_parameter_of_a_mutation_for_a_hand()
    {
        const string mutation =
            "mutation m(id: Int, name: optional String) {\n  delete Venue v where v.id == id\n}\n";

        var (_, converted) = Convert("units.goql", mutation);

        await Assert.That(converted).IsEqualTo(mutation);
    }

    [Test]
    public async Task Keeps_the_length_of_a_migration_which_still_replays()
    {
        const string Recorded = "create entity A { a: String @length(8) }";

        var (_, converted) = Convert("0001_a.goml", Recorded);

        await Assert.That(converted).IsEqualTo(Recorded);
    }

    [Test]
    [Arguments("entity E { id: Int { constraint primary; } }", "entity E { id: Int @primary }")]
    [Arguments(
        "entity E {\n  id: Int { constraint primary; annotation column(\"k\"); } # key\n}\n",
        "entity E {\n  id: Int @primary @column(\"k\") # key\n}\n"
    )]
    [Arguments(
        "entity E {\n  sku: String? {\n    # the code\n    constraint unique as e_sku; # once\n    constraint max_length(32);\n  }\n}\n",
        "entity E {\n  # the code\n  # once\n  sku: String? @unique(name: \"e_sku\") @max_length(32)\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n\n  # both\n  constraint unique on (a, b) as ab; # why\n  b: Int;\n}\n",
        "# both\n# why\nentity E {\n  a: Int\n\n  b: Int\n\n  rules {\n    unique(a, b, name: \"ab\")\n  }\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n\n  // both\n  constraint unique on (a, b) as ab; // why\n  b: Int;\n}\n",
        "// both\n// why\nentity E {\n  a: Int\n\n  b: Int\n\n  rules {\n    unique(a, b, name: \"ab\")\n  }\n}\n"
    )]
    [Arguments(
        "entity E {\n  sku: String? {\n    constraint unique; // once\n  }\n}\n",
        "entity E {\n  // once\n  sku: String? @unique\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n\n  constraint check (a > 0 && a < 9);\n}\n",
        "entity E {\n  a: Int @check(a > 0 && a < 9, name: \"e_check\")\n}\n"
    )]
    [Arguments(
        "module m db(\"s\");\n\nentity E db(\"x\", \"t\") {\n  n: Int { constraint range(max = 9, min = 1); }\n}\n",
        "module m @schema(\"s\")\n\n@table(\"t\", schema: \"x\")\nentity E {\n  n: Int @range(1, 9)\n}\n"
    )]
    [Arguments(
        "scalar Name extending String {\n  constraint min_length(3);\n  constraint regex(\"^a\");\n}\n",
        "scalar Name extending String @min_length(3) @regex(\"^a\")\n"
    )]
    [Arguments("scalar S extending Int { }", "scalar S extending Int")]
    [Arguments("entity Other db(\"t\")", "@table(\"t\") entity Other")]
    [Arguments("entity E db(\"\") { a: Int; }", "entity E { a: Int }")]
    [Arguments(
        "entity E { n: Int { constraint range(min = -5, max = -1); constraint one_of(-1, -2); } }",
        "entity E { n: Int @range(-5, -1) @one_of(-1, -2) }"
    )]
    [Arguments(
        "entity E { r: Double { constraint min_exclusive(-0.5); constraint max(max = -1.25); } }",
        "entity E { r: Double @min_exclusive(-0.5) @max(-1.25) }"
    )]
    [Arguments(
        "entity E { @primary id: Int; c: String { constraint regex(\"a\\\"b\"); } }",
        "entity E { id: Int @primary; c: String @regex(\"a\\\"b\") }"
    )]
    // A number with an exponent is one number, with the sign that is in front of it or of its exponent.
    [Arguments(
        "entity E { n: Double { constraint range(min = -1.5E+3, max = 1e3); } }",
        "entity E { n: Double @range(-1.5E+3, 1e3) }"
    )]
    [Arguments(
        "entity E { n: Int { constraint one_of(-1e1, 2E2); } r: Double { constraint max(2.5e-3); } }",
        "entity E { n: Int @one_of(-1e1, 2E2); r: Double @max(2.5e-3) }"
    )]
    // A mark of comment inside a text is no comment: what holds it stays on the line of its entity.
    [Arguments(
        "entity E { u: String; constraint check (u != \"http://a#b\"); }",
        "entity E { u: String @check(u != \"http://a#b\", name: \"e_check\") }"
    )]
    // A comma after the last one was read by the compiler of those forms.
    [Arguments(
        "entity E { n: Int { constraint one_of(1, 2,); } }",
        "entity E { n: Int @one_of(1, 2) }"
    )]
    [Arguments(
        "entity E { a: Int; b: Int; constraint unique on (a, b,); }",
        "entity E { a: Int; b: Int; rules { unique(a, b) } }"
    )]
    // A block comment is about what a line comment would be, and may span lines.
    [Arguments(
        "entity E {\n  a: Int;\n\n  /* both */\n  constraint unique on (a, b); /* why */\n  b: Int;\n}\n",
        "/* both */\n/* why */\nentity E {\n  a: Int\n\n  b: Int\n\n  rules {\n    unique(a, b)\n  }\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n  /* one\n\n     two */ /* more */\n  constraint unique on (a); /* three\n  four */\n  b: Int;\n}\n",
        "/* one\n\n     two */ /* more */\n/* three\n  four */\nentity E {\n  a: Int @unique\n  b: Int\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n  constraint unique on (a); /* x */ // y\n  b: Int;\n}\n",
        "/* x */ // y\nentity E {\n  a: Int @unique\n  b: Int\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int; /* of a,\n  still */\n  constraint unique on (a);\n}\n",
        "entity E {\n  a: Int @unique /* of a,\n  still */\n}\n"
    )]
    [Arguments(
        "/* entity E { n: Int { constraint max(1); } } */\nentity F { a: Int { constraint max(2); } }",
        "/* entity E { n: Int { constraint max(1); } } */\nentity F { a: Int @max(2) }"
    )]
    [Arguments(
        "entity E { n: /* c */ Int { constraint max(1); } }",
        "entity E { n: /* c */ Int @max(1) }"
    )]
    [Arguments(
        "entity E { u: String; constraint check (u != \"/*\"); }",
        "entity E { u: String @check(u != \"/*\", name: \"e_check\") }"
    )]
    // A line comment ends where C# ends a line.
    [Arguments(
        "# one\u2028entity E { a: Int { constraint max(1); } }",
        "# one\u2028entity E { a: Int @max(1) }"
    )]
    [Arguments(
        "// one\u0085entity E { a: Int { constraint max(1); } }",
        "// one\u0085entity E { a: Int @max(1) }"
    )]
    [Arguments(
        "# one\rentity E { a: Int { constraint max(1); } }",
        "# one\rentity E { a: Int @max(1) }"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n  /* why */ constraint unique on (a);\n}\n",
        "/* why */\nentity E {\n  a: Int @unique\n}\n"
    )]
    [Arguments(
        "entity E {\n  a: Int;\n  # first\n  /* why,\n  */ /* too */ constraint unique on (a);\n}\n",
        "# first\n/* why,\n  */ /* too */\nentity E {\n  a: Int @unique\n}\n"
    )]
    public async Task Rewrites_the_old_forms(string old, string expected)
    {
        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    // 038: what declares one thing takes its annotations after its type, or its name.
    [Test]
    [Arguments(
        "entity E { @primary @generated id: Long; }",
        "entity E { id: Long @primary @generated }"
    )]
    [Arguments(
        "@schema(\"s\") module m;\n\n@min(0)\nscalar S extending Int;\n",
        "module m @schema(\"s\")\n\nscalar S extending Int @min(0)\n"
    )]
    [Arguments(
        "@table(\"t\")\n@unique(a, b)\nentity E {\n  @column(\"o\")\n  owner: U?;\n  @unique a: Int @max(9);\n}\n",
        "@table(\"t\")\nentity E {\n  owner: U? @column(\"o\")\n  a: Int @unique @max(9)\n\n  rules {\n    unique(a, b)\n  }\n}\n"
    )]
    [Arguments(
        "create @schema(\"public\") module s;\nalter @table(\"t\") entity C {\n  add @column(\"cel\") mobile: String = \"none\";\n  add @unique(mobile);\n  remove @table;\n}\n",
        "create module s @schema(\"public\")\nalter @table(\"t\") entity C {\n  add mobile: String @column(\"cel\") = \"none\"\n  add unique(mobile)\n  remove @table\n}\n"
    )]
    // A comment between an annotation and its member goes before the member.
    [Arguments(
        "entity E {\n  @unique # why\n  /* and */\n  a: Int; # kept\n}\n",
        "entity E {\n  # why\n  /* and */\n  a: Int @unique # kept\n}\n"
    )]
    [Arguments(
        "alter entity C {\n  add @unique # why\n    a: Int;\n}\n",
        "alter entity C {\n  # why\n  add a: Int @unique\n}\n"
    )]
    [Arguments(
        "entity E { @order_by(at) lines: List<L>(owner: e); @unique(name: \"k\") a: Int = 1; }",
        "entity E { lines: List<L>(order: at, owner: e); a: Int @unique(name: \"k\") = 1 }"
    )]
    // 100 columns are one line; one more puts each annotation after the first on a line of its own.
    [Arguments(
        "entity E {\n  @unique @column(\"cod_cliente\") @regex(\"^[A-Z]{3}[0-9]{4}[A-Z]{3}[0-9]{4}[A-Z]+xxx$\")\n  code: String;\n}\n",
        "entity E {\n  code: String @unique @column(\"cod_cliente\") @regex(\"^[A-Z]{3}[0-9]{4}[A-Z]{3}[0-9]{4}[A-Z]+xxx$\")\n}\n"
    )]
    [Arguments(
        "entity E {\n  @unique @column(\"cod_cliente\") @regex(\"^[A-Z]{3}[0-9]{4}[A-Z]{3}[0-9]{4}[A-Z]+xxx$\")\n  code2: String;\n}\n",
        "entity E {\n  code2: String @unique\n    @column(\"cod_cliente\")\n    @regex(\"^[A-Z]{3}[0-9]{4}[A-Z]{3}[0-9]{4}[A-Z]+xxx$\")\n}\n"
    )]
    [Arguments(
        "entity E {\n  id: Int primary;\n  v: Long concurrency db(\"ver\");\n}\n",
        "entity E {\n  id: Int @primary\n  v: Long @concurrency @column(\"ver\")\n}\n"
    )]
    public async Task Moves_the_annotations_after_the_type(string old, string expected)
    {
        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(exitCode).IsEqualTo(0);

        var (_, again) = Convert("schema.goql", converted);

        await Assert.That(again).IsEqualTo(expected);
    }

    // 'sql(database) {' is 'database::sql {'; a body is left byte by byte.
    // A text of SQL is none to the converter, which would otherwise take what it says for a declaration.
    [Test]
    [Arguments("sql { SELECT 'entity E { @primary id: Int; }'; }")]
    [Arguments("postgres::sql { SELECT $$ @max_length(3) name: String; $$; }")]
    [Arguments("sqlite::sql { SELECT [@primary id: Int;] FROM t; }")]
    public async Task Leaves_the_body_of_a_sql_block_byte_by_byte(string text)
    {
        var (exitCode, converted) = Convert("0001_shop.goml", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("sql(postgres) { SELECT 1; }", "postgres::sql { SELECT 1; }")]
    [Arguments("sql(sqlite) {\r\n  SELECT 1;\r\n}\r\n", "sqlite::sql {\r\n  SELECT 1;\r\n}\r\n")]
    [Arguments("sql(postgres, sqlite) { SELECT 1; }", "sql { SELECT 1; }")]
    [Arguments("sql (sqlite,postgres)\n{ SELECT 1; }", "sql\n{ SELECT 1; }")]
    [Arguments(
        "declare { } run {\n  sql(postgres) { SELECT 1 }\n  sql(sqlite)   { SELECT 2 }\n}\n",
        "declare { } run {\n  postgres::sql { SELECT 1 }\n  sqlite::sql   { SELECT 2 }\n}\n"
    )]
    [Arguments(
        "sql(postgres) { SELECT $$ } \" sql(sqlite) { @primary id: Int; } $$; -- sql(sqlite) {\n }\nsql(sqlite) { SELECT [}] }",
        "postgres::sql { SELECT $$ } \" sql(sqlite) { @primary id: Int; } $$; -- sql(sqlite) {\n }\nsqlite::sql { SELECT [}] }"
    )]
    [Arguments(
        "sql { SELECT '} sql(postgres) {', \"@primary id: Int;\"; /* { */ }\ncreate entity E { @primary id: Int; }",
        "sql { SELECT '} sql(postgres) {', \"@primary id: Int;\"; /* { */ }\ncreate entity E { id: Int @primary }"
    )]
    [Arguments(
        "create entity sql { @primary id: Int; }\n// sql(postgres) { }\n",
        "create entity sql { id: Int @primary }\n// sql(postgres) { }\n"
    )]
    public async Task Writes_the_database_of_a_sql_block_before_it(string old, string expected)
    {
        var (exitCode, converted) = Convert("0001_shop.goml", old);

        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(exitCode).IsEqualTo(0);

        var (_, again) = Convert("0001_shop.goml", converted);

        await Assert.That(again).IsEqualTo(expected);
    }

    [Test]
    [Arguments(
        "Tests.cs",
        "var a = \"sql(postgres) { SELECT '}' }\";",
        "var a = \"postgres::sql { SELECT '}' }\";"
    )]
    [Arguments(
        "Tests.cs",
        "var a = \"\"\"\n    sql(sqlite) {\n      SELECT 1;\n    }\n    \"\"\";",
        "var a = \"\"\"\n    sqlite::sql {\n      SELECT 1;\n    }\n    \"\"\";"
    )]
    [Arguments(
        "guide.md",
        "```goml\nsql(postgres) { SELECT 1; }\n```\n",
        "```goml\npostgres::sql { SELECT 1; }\n```\n"
    )]
    public async Task Writes_it_in_the_strings_of_C_sharp_and_in_Markdown(
        string name,
        string old,
        string expected
    )
    {
        var (_, converted) = Convert(name, old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    // The list that holds the compiler and the grammar to where a body ends holds the converter too: the block after
    // each body is converted, and nothing inside it is.
    [Test]
    public async Task Ends_each_body_where_the_compiler_ends_it()
    {
        var cases = JsonNode
            .Parse(File.ReadAllText(SqlBlockCases()))!
            .AsArray()
            .Where(x => (string?)x!["result"] == "closes")
            .Select(x => ((string)x!["body"]!, (string)x!["databases"]!))
            .ToList();

        var old = new StringBuilder();
        var expected = new StringBuilder();

        foreach (var (listed, databases) in cases)
        {
            // Text of the body that reads as an old block: converted only by a converter that ends the body before it.
            var body = listed + "\n;sql(sqlite) { };";

            var (before, after) =
                databases == "both" ? ("sql", "sql") : ($"sql({databases})", $"{databases}::sql");

            old.Append(before).Append(" {").Append(body).Append("}\nsql(sqlite) { }\n");
            expected.Append(after).Append(" {").Append(body).Append("}\nsqlite::sql { }\n");
        }

        var (_, converted) = Convert("0001_shop.goml", old.ToString());

        await Assert.That(cases).IsNotEmpty();
        await Assert.That(converted).IsEqualTo(expected.ToString());
    }

    // 'sql' is a name like any other: what follows 'extending' opens the body of an entity.
    [Test]
    [Arguments(
        "schema.goql",
        "entity E extending sql { @primary id: Int; }",
        "entity E extending sql { id: Int @primary }"
    )]
    [Arguments(
        "Tests.cs",
        "var a = \"entity E extending Audited, sql { @primary id: Int; }\";",
        "var a = \"entity E extending Audited, sql { id: Int @primary }\";"
    )]
    public async Task Takes_no_body_of_an_entity_for_one_of_SQL(
        string name,
        string old,
        string expected
    )
    {
        var (exitCode, converted) = Convert(name, old);

        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task Leaves_a_list_of_databases_that_holds_a_comment()
    {
        const string old = "sql(postgres /* only */) { SELECT 1; }";

        var (exitCode, converted, output) = Run("0001_shop.goml", old);

        await Assert.That(converted).IsEqualTo(old);
        await Assert.That(output).Contains("comment");
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    public async Task Says_that_a_migration_it_changes_has_to_be_locked_again()
    {
        var (exitCode, converted, output) = Run(
            "0001_shop.goml",
            "create entity E { @primary id: Int; }\n"
        );

        await Assert.That(converted).IsEqualTo("create entity E { id: Int @primary }\n");
        await Assert.That(output).Contains("goodb migration lock");
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments(
        "var a = \"entity E { @primary id: Int; }\";",
        "var a = \"entity E { id: Int @primary }\";"
    )]
    [Arguments(
        "var a = $$\"\"\"\n    entity E {\n      @column(\"{{x}}\") a: Int;\n    }\n    \"\"\";",
        "var a = $$\"\"\"\n    entity E {\n      a: Int @column(\"{{x}}\")\n    }\n    \"\"\";"
    )]
    public async Task Moves_the_annotations_in_the_strings_of_C_sharp(string old, string expected)
    {
        var (_, converted) = Convert("Tests.cs", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    [Arguments(
        "entity E { @order_by(at) lines: List<L>; @key(code) by: Map<String, L>; }",
        "entity E { lines: List<L>(order: at); by: Map<String, L>(key: code) }"
    )]
    [Arguments(
        "entity E {\n  @order_by(group desc, at)\n  lines: List<L>;\n}\n",
        "entity E {\n  lines: List<L>(order: [group desc, at])\n}\n"
    )]
    [Arguments(
        "entity E {\r\n  // by day\r\n  @order_by(at desc) // newest\r\n  lines: List<L>;\r\n}\r\n",
        "entity E {\r\n  // by day\r\n  // newest\r\n  lines: List<L>(order: at desc)\r\n}\r\n"
    )]
    [Arguments(
        "entity E {\n  @order_by(at desc, // between\n    id) lines: List<L>;\n}\n",
        "entity E {\n  lines: List<L>(order: [at desc, // between\n    id])\n}\n"
    )]
    [Arguments(
        "entity E {\n  @order_by(at // last\n  )\n  lines: List<L>;\n}\n",
        "entity E {\n  lines: List<L>(order: at // last\n  )\n}\n"
    )]
    [Arguments(
        "entity E { @order_by(at) lines: List<L>(owner: e); }",
        "entity E { lines: List<L>(order: at, owner: e) }"
    )]
    public async Task Moves_the_annotations_of_a_collection_into_its_parentheses(
        string old,
        string expected
    )
    {
        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("entity E { @order_by(at) lines: Set<L>; }")]
    [Arguments("entity E { @key(code) lines: Bag<L>; }")]
    [Arguments("entity E { @key(code) name: String; }")]
    [Arguments("entity E { @order_by(\"at\") lines: List<L>; }")]
    [Arguments("entity E { @key(a, b) lines: Map<Int, L>; }")]
    public async Task Leaves_and_reports_an_annotation_it_cannot_move(string text)
    {
        var (exitCode, converted) = Convert("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    public async Task Says_that_a_value_was_never_a_collection()
    {
        var (_, _, output) = Run("schema.goql", "entity E { @key(code) name: String; }");

        await Assert.That(output).Contains("'@key' is not before a Map, and was an error");
    }

    // The type of the member may be an alias of the collection, which another file can declare.
    [Test]
    [Arguments("entity E { @order_by(at) lines: Lines; }", "a List", "Lines(order: …)")]
    [Arguments("entity E { @key(code) by: ByCode; }", "a Map", "ByCode(key: …)")]
    public async Task Says_where_the_option_goes_when_the_type_is_a_name(
        string text,
        string collection,
        string written
    )
    {
        var (exitCode, converted, output) = Run("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains($"does not say that it is {collection}");
        await Assert.That(output).Contains($"write '{written}'");
    }

    [Test]
    [Arguments("var a = \"SELECT v FROM t WHERE k = @key\";")]
    [Arguments("var a = \"SELECT v FROM t ORDER BY @order_by, v\";")]
    public async Task A_parameter_of_SQL_is_no_annotation(string code)
    {
        var (exitCode, converted) = Convert("Queries.cs", code);

        await Assert.That(converted).IsEqualTo(code);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments(
        "var a = \"entity E { @order_by(at) lines: List<L>; }\";",
        "var a = \"entity E { lines: List<L>(order: at) }\";"
    )]
    public async Task Moves_the_annotations_in_a_C_sharp_string(string old, string expected)
    {
        var (_, converted) = Convert("Tests.cs", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    [Arguments(
        "entity E { id: Int @primary; db: String }\nquery q(id: Int) { from E e select e { a: { b } } }\n"
    )]
    [Arguments("module m @schema(\"s\")\nentity E { a: Int; b: Int; rules { unique(a, b) } }\n")]
    public async Task Leaves_a_converted_file_as_it_is(string text)
    {
        var (exitCode, converted) = Convert("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("/* entity E { a: Int { constraint max(1); } }")]
    [Arguments("constraint unique on (a, b);")]
    [Arguments("entity E { a: Int; constraint min(0) on (a); }")]
    [Arguments("entity E { a: Int { constraint unique on (a, b); } b: Int; }")]
    [Arguments("module m db(\"a\", \"b\");")]
    [Arguments("module m db(\"\");")]
    [Arguments("entity E db(\"a\", \"\") { a: Int; }")]
    [Arguments("entity E db() { a: Int; }")]
    [Arguments("scalar S extending Int { constraint unique on (a, b); }")]
    [Arguments("entity E { a: Int; b: Int; constraint check (b > a) on (a); }")]
    [Arguments("entity E { a: Int { constraint min(1, 2); } }")]
    [Arguments("entity E { a: Int { constraint min; } }")]
    [Arguments("entity E { a: Int { constraint range(max = 9); } }")]
    [Arguments("entity E { a: Int { constraint primary(1); } }")]
    [Arguments("entity E { a: String { constraint regex; } }")]
    public async Task Leaves_and_reports_what_it_cannot_convert(string text)
    {
        var (exitCode, converted) = Convert("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    [Arguments(
        "var a = \"module d;\\nentity E { id: Int { constraint primary; } a: String { constraint unique as k; } }\";",
        "var a = \"module d\\nentity E { id: Int @primary; a: String @unique(name: \\\"k\\\") }\";"
    )]
    [Arguments(
        "var a = $$\"\"\"\n    entity E { {{Id}} n: Int { constraint min(0); } constraint unique on (n, m); }\n    \"\"\";",
        "var a = $$\"\"\"\n    entity E { {{Id}} n: Int @min(0); rules { unique(n, m) } }\n    \"\"\";"
    )]
    [Arguments(
        "var a = $\"entity E {{ id: Int {{ constraint primary; }} {members} }}\"; // id: Int { constraint primary; }",
        "var a = $\"entity E {{ id: Int @primary; {members} }}\"; // id: Int { constraint primary; }"
    )]
    [Arguments(
        "var a = $$\"\"\"\n    {{(x is null ? \"\" : $\"entity E {{ id: {x} {{ constraint primary; }} }}\")}}\n    \"\"\";",
        "var a = $$\"\"\"\n    {{(x is null ? \"\" : $\"entity E {{ id: {x} @primary }}\")}}\n    \"\"\";"
    )]
    [Arguments(
        "var a = \"entity E { a: Int; \"\n    + \"constraint check (a > 0); }\";",
        "var a = \"entity E { a: Int @check(a > 0, name: \\\"e_check\\\") \"\n    + \"}\";"
    )]
    public async Task Rewrites_the_GoodbQL_of_C_sharp_strings(string old, string expected)
    {
        var (_, converted) = Convert("Tests.cs", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    // `Name: Type {}` is how other things are written too.
    [Test]
    [Arguments("Tests.cs", "var a = \"Status: Pending {}\";")]
    [Arguments("Tests.cs", "var a = $\"Totals: Summary {{}}\";")]
    [Arguments("guide.md", "```\nResult: Ok {}\n```\n")]
    public async Task Leaves_an_empty_block_outside_an_entity(string name, string text)
    {
        var (exitCode, converted) = Convert(name, text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task Keeps_the_comments_inside_a_statement_of_an_entity()
    {
        var (_, converted) = Convert(
            "schema.goql",
            "entity E {\n  a: Int;\n  b: Int;\n  constraint unique on (\n    a, # first\n    b\n  );\n}\n"
        );

        await Assert
            .That(converted)
            .IsEqualTo(
                "# first\nentity E {\n  a: Int\n  b: Int\n\n  rules {\n    unique(a, b)\n  }\n}\n"
            );
    }

    // A comment inside an expression goes with the expression, and is not written again.
    [Test]
    [Arguments(
        "entity E {\n  n: Int;\n  constraint check (n > 0 # why\n    && n < 9);\n}\n",
        "entity E {\n  n: Int @check(n > 0 # why\n    && n < 9, name: \"e_check\")\n}\n"
    )]
    [Arguments(
        "entity E {\n  n: Int {\n    constraint check (n > 0 # why\n      && n < 9);\n  }\n}\n",
        "entity E {\n  n: Int @check(n > 0 # why\n      && n < 9)\n}\n"
    )]
    [Arguments(
        "scalar S extending Int {\n  constraint check (value > 0 # why\n    && value < 9);\n}\n",
        "scalar S extending Int @check(value > 0 # why\n    && value < 9)\n"
    )]
    public async Task Keeps_a_comment_of_an_expression_once(string old, string expected)
    {
        var (_, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Reports_an_empty_block_of_a_value_type_outside_an_entity()
    {
        const string text = "var m = \"  id: Long {}\";";

        var (exitCode, converted) = Convert("Tests.cs", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    public async Task Leaves_and_reports_a_constraint_of_a_reference()
    {
        const string text =
            "entity U { id: Int @primary; }\nentity E { owner: U { constraint unique; } }\n";

        var (exitCode, converted) = Convert("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    // An interpolation cannot go into a literal that does not interpolate.
    [Test]
    public async Task Leaves_strings_it_would_have_to_move_an_interpolation_across()
    {
        const string text =
            "var a = \"entity E { a: Int; \"\n    + $\"constraint check ({x}); }}\";";

        var (exitCode, converted) = Convert("Tests.cs", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    public async Task Rewrites_the_code_blocks_of_Markdown_alone()
    {
        const string prose =
            "Write `id: Int { constraint primary; }`.\n\n```sql\nid: Int { constraint primary; }\n```\n\n";

        var (_, converted) = Convert(
            "guide.md",
            prose + "- item:\n\n  ```goodbql\n  id: Int { constraint primary; }\n  ```\n"
        );

        await Assert
            .That(converted)
            .IsEqualTo(prose + "- item:\n\n  ```goodbql\n  id: Int @primary\n  ```\n");
    }

    // A goml block of Markdown is converted as a migration (ConvertGoml), not as a schema (ConvertGoql):
    // single-argument @length and unnamed single-member checks in rules stay as recorded.
    [Test]
    public async Task Converts_a_goml_block_of_Markdown_as_a_migration()
    {
        const string old = """
            ```goml
            create entity Item {
              @primary id: Int;
              code: String @length(8);
              price: Int;

              rules {
                check(price > 0);
              }
            }
            ```

            ```goql
            entity Item {
              @primary id: Int;
              code: String @length(8);
              price: Int;

              rules {
                check(price > 0);
              }
            }
            ```
            """;

        const string expected = """
            ```goml
            create entity Item {
              id: Int @primary
              code: String @length(8)
              price: Int

              rules {
                check(price > 0)
              }
            }
            ```

            ```goql
            entity Item {
              id: Int @primary
              code: String @length(8, 8)
              price: Int @check(price > 0, name: "item_check")
            }
            ```
            """;

        var (exitCode, converted, output) = Run("guide.md", old);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).DoesNotContain("left");
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, again, _) = Run("guide.md", converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(again).IsEqualTo(expected);
    }

    // The span of a table is a fragment: a glob in one opens no comment that would have to be closed.
    [Test]
    public async Task Says_nothing_of_a_glob_in_the_code_of_a_table()
    {
        const string table = "| a | b |\n| --- | --- |\n| `**/*.goql` | all |\n";

        var (exitCode, converted) = Convert("guide.md", table);

        await Assert.That(converted).IsEqualTo(table);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    // A collection of values is a column (037), and takes its annotations after its type.
    [Test]
    [Arguments(
        "entity E {\n  @column(\"etiquetas\") tags: Set<String>;\n}\n",
        "entity E {\n  tags: Set<String> @column(\"etiquetas\")\n}\n"
    )]
    [Arguments(
        "create entity E { @column(\"nomes\") titles: Map<String, String>; }",
        "create entity E { titles: Map<String, String> @column(\"nomes\") }"
    )]
    public async Task Moves_the_annotations_after_the_type_of_a_collection_of_values(
        string old,
        string expected
    )
    {
        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(Convert("schema.goql", converted).Converted).IsEqualTo(converted);
    }

    // The code of a table has no block to stand in. That of the prose says what the sentence is about, old forms too.
    [Test]
    [Arguments(
        "| `scalar` | `@max_length(5) scalar Locale extending String;` |\n",
        "| `scalar` | `scalar Locale extending String @max_length(5)` |\n"
    )]
    [Arguments(
        "  | ``@primary id: Uuid;`` | a `@key` | `@schema(\"s\") module m;` |\r\n",
        "  | ``id: Uuid @primary`` | a `@key` | `module m @schema(\"s\")` |\r\n"
    )]
    [Arguments("| `@check(a \\|\\| b) flag: Bool;` |\n", "| `flag: Bool @check(a \\|\\| b)` |\n")]
    public async Task Rewrites_the_inline_code_of_a_Markdown_table(string old, string expected)
    {
        var (exitCode, converted) = Convert("guide.md", "| a | b |\n| --- | --- |\n" + old);

        await Assert.That(converted).IsEqualTo("| a | b |\n| --- | --- |\n" + expected);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    // A name that is empty named nothing, so it is dropped.
    [Test]
    public async Task Drops_an_empty_column_name()
    {
        var (_, converted) = Convert(
            "schema.goql",
            "entity E { a: Int { annotation column(\"\"); } }"
        );

        await Assert.That(converted).IsEqualTo("entity E { a: Int; }");
    }

    // A '}' of a string, a character or a comment does not end a hole.
    [Test]
    [Arguments(
        "var a = $\"entity E {{ a: Int; {x ?? \"}\"} b: Int {{ constraint min(0); }} }}\";",
        "var a = $\"entity E {{ a: Int; {x ?? \"}\"} b: Int @min(0) }}\";"
    )]
    [Arguments(
        "var a = $\"entity E {{ {F('}', /* } */ @\"}\")} b: Int {{ constraint min(0); }} }}\";",
        "var a = $\"entity E {{ {F('}', /* } */ @\"}\")} b: Int @min(0) }}\";"
    )]
    [Arguments(
        "var a = $$\"\"\"\n    entity E { {{F(\"}\")}} b: Int { constraint min(0); } }\n    \"\"\";",
        "var a = $$\"\"\"\n    entity E { {{F(\"}\")}} b: Int @min(0) }\n    \"\"\";"
    )]
    public async Task Reads_past_the_strings_of_a_hole(string old, string expected)
    {
        var (_, converted) = Convert("Tests.cs", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    [Arguments("\\x41", "A")]
    [Arguments("\\U00000041", "A")]
    [Arguments("\\u0041", "A")]
    [Arguments("\\U0001F600", "\U0001F600")]
    [Arguments("\\0", "\\u0000")]
    [Arguments("\\a", "\\u0007")]
    public async Task Reads_the_escapes_of_C_sharp(string escape, string written)
    {
        var (_, converted) = Convert(
            "Tests.cs",
            $"var a = \"entity E {{ n: Int {{ annotation column(\\\"k{escape}\\\"); }} }}\";"
        );

        await Assert
            .That(converted)
            .IsEqualTo($"var a = \"entity E {{ n: Int @column(\\\"k{written}\\\") }}\";");
    }

    [Test]
    [Arguments("var a = \"entity E { a: Int { constraint min(0); } \\q }\";")]
    [Arguments("var a = \"entity E { a: Int { constraint min(0); } \\x }\";")]
    [Arguments("var a = \"entity E { a: Int { constraint min(0); } }")]
    [Arguments("var a = $\"entity E {{ {x b: Int {{ constraint min(0); }} }}\";")]
    [Arguments("var a = $$\"\"\"\n    entity E { a: Int { constraint min(0); } {{x }\n    \"\"\";")]
    [Arguments("var a = $\"\"\"entity E { constraint }{\"\"\";")]
    public async Task Leaves_and_reports_a_string_it_cannot_read(string text)
    {
        var (exitCode, converted) = Convert("Tests.cs", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    [Arguments(
        "schema.goql",
        "entity E { a: Int { constraint min(0); } }\r",
        "entity E { a: Int @min(0) }\r"
    )]
    [Arguments("schema.goql", "entity E {\n  a: Int;\n  constraint check (a > 0);\r", null)]
    [Arguments("schema.goql", "entity E {\r  a: Int;\r  constraint check (a > 0);\r}\r", null)]
    [Arguments("schema.goql", "constraint\r", null)]
    [Arguments("schema.goql", "module m db(\"s\")\r", null)]
    [Arguments("Tests.cs", "var a = \"x\";\r", null)]
    [Arguments("Tests.cs", "var a = '\r", null)]
    [Arguments("guide.md", "```goql\nentity E { a: Int { constraint min(0); } }\r", null)]
    public async Task Takes_a_file_that_ends_in_a_bare_carriage_return(
        string name,
        string text,
        string? expected
    )
    {
        var (_, converted) = Convert(name, text);

        if (expected is not null)
        {
            await Assert.That(converted).IsEqualTo(expected);
        }
    }

    [Test]
    [Arguments("scalar S extending Int { constraint bogus; }")]
    [Arguments("scalar S extending Int { constraint min(0); constraint bogus; }")]
    [Arguments("scalar S extending Int { constraint min(0); oops }")]
    public async Task Reports_a_refused_scalar_once(string text)
    {
        var (exitCode, converted, output) = Run("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output.Split("schema.goql:").Length).IsEqualTo(2);
    }

    [Test]
    public async Task A_file_that_is_not_utf8_is_left_as_it_is()
    {
        // 'é' of Latin-1, which decoding with replacement would write back as U+FFFD.
        byte[] bytes =
        [
            .. "# caf"u8,
            0xE9,
            .. "\nscalar S extending Int { constraint min(0); }\n"u8,
        ];

        var (exitCode, converted, output) = Run("a.goql", bytes);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted.SequenceEqual(bytes)).IsTrue();
        await Assert.That(output).Contains("not UTF-8");
    }

    // Converted, each would say less than it did, or be no annotation at all.
    [Test]
    [Arguments(
        "entity E { a: Int { annotation column(\"a\", \"extra\"); } }",
        "'column' takes one text"
    )]
    [Arguments(
        "entity E { b: Int { constraint max(max = ); } }",
        "'max' has an argument that is no value"
    )]
    [Arguments(
        "entity E { e: Int { constraint one_of(1,,2); } }",
        "'one_of' has an argument that is no value"
    )]
    [Arguments(
        "entity E { f: Int { constraint max(-); } }",
        "'max' has an argument that is no value"
    )]
    [Arguments(
        "scalar S extending Int { constraint max(max = ); }",
        "'max' has an argument that is no value"
    )]
    [Arguments(
        "entity E { a: Int { constraint one_of(1 2); } }",
        "'one_of' has arguments without a ',' between them"
    )]
    [Arguments(
        "entity E { a: String { constraint one_of(\"a\"\"b\"); } }",
        "'one_of' has arguments without a ',' between them"
    )]
    [Arguments(
        "entity E { a: Int { constraint range(min = 1 max = 2); } }",
        "'range' has arguments without a ',' between them"
    )]
    [Arguments(
        "scalar S extending Int { constraint one_of(1 -2); }",
        "'one_of' has arguments without a ',' between them"
    )]
    [Arguments(
        "entity E { a: Int; b: Int; constraint unique on (a b); }",
        "'unique' has an 'on (…)' that is no list of members"
    )]
    [Arguments(
        "entity E { a: Int; b: Int; constraint primary on (a.b); }",
        "'primary' has an 'on (…)' that is no list of members"
    )]
    [Arguments(
        "entity E { a: Int; b: Int; constraint unique on (a,, b); }",
        "'unique' has an 'on (…)' that is no list of members"
    )]
    [Arguments("entity E db(\"a\" \"b\") { a: Int; }", "db(…) after an entity takes")]
    [Arguments("entity E db(\"a\", \"b\",) { a: Int; }", "db(…) after an entity takes")]
    [Arguments("module m db(\"a\",);", "db(…) after 'module' takes one name")]
    public async Task Leaves_and_reports_what_it_cannot_write(string old, string note)
    {
        var (exitCode, converted, output) = Run("schema.goql", old);

        await Assert.That(converted).IsEqualTo(old);
        await Assert.That(output).Contains(note);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    // A '@' in a text that is no GoodbQL, however much what follows it looks like a member.
    [Test]
    [Arguments("Code.cs", "class C\n{\n    string M => \"@daniel status: ok\";\n}\n")]
    [Arguments("notes.md", "```\n@param name: string\n```\n")]
    public async Task Leaves_a_word_that_is_no_annotation_where_it_is(string name, string text)
    {
        var (exitCode, converted, output) = Run(name, text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(output).IsEmpty();
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("@primary")]
    [Arguments("@concurrency")]
    [Arguments("@unique")]
    [Arguments("@check(a > 0)")]
    [Arguments("@one_of(1, 2)")]
    [Arguments("@max(1)")]
    [Arguments("@min(1)")]
    [Arguments("@max_exclusive(1)")]
    [Arguments("@min_exclusive(1)")]
    [Arguments("@max_length(1)")]
    [Arguments("@min_length(1)")]
    [Arguments("@length(1, 1)")]
    [Arguments("@range(1, 2)")]
    [Arguments("@regex(\"a\")")]
    [Arguments("@column(\"a\")")]
    [Arguments("@generated")]
    [Arguments("@default(1)")]
    public async Task Moves_every_annotation_there_is(string annotation)
    {
        var (_, converted) = Convert("schema.goql", $"entity E {{ {annotation} a: Int; }}");

        await Assert.That(converted).IsEqualTo($"entity E {{ a: Int {annotation} }}");
    }

    [Test]
    [Arguments("@schema(\"s\") a: Int;")]
    [Arguments("@regex(\"x\") code: String;")]
    public async Task Says_once_that_a_text_could_not_be_read(string goodbql)
    {
        // An escape that C# does not have leaves no certain reading.
        var code =
            $"class C\n{{\n    string M => \"{goodbql.Replace("\"", "\\\"", StringComparison.Ordinal)} \\q\";\n}}\n";

        var (exitCode, converted, output) = Run("Code.cs", code);

        await Assert.That(converted).IsEqualTo(code);
        await Assert.That(output.Split("could not be read with certainty").Length).IsEqualTo(2);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    // A word after 'constraint' is no old form unless a statement follows.
    [Test]
    public async Task Does_not_take_a_sentence_for_an_old_form()
    {
        const string code =
            "class C\n{\n    string M(string name) => $\"a constraint of '{name}'\";\n}\n";

        var (exitCode, converted, output) = Run("Code.cs", code);

        await Assert.That(output).IsEmpty();
        await Assert.That(converted).IsEqualTo(code);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    // Only a comment of the statement's own line goes with it.
    [Test]
    public async Task Does_not_take_a_comment_of_the_next_line_for_a_trailing_one()
    {
        const string old =
            "entity E {\n  a: Int;\n  constraint unique on (a);\u2028  # of b\n  b: Int;\n}\n";

        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(converted).StartsWith("entity E {\n  a: Int @unique");
        await Assert.That(converted).Contains("\u2028  # of b\n  b: Int");
        await Assert.That(exitCode).IsEqualTo(0);
    }

    // Without its ';' it cannot be read, and is no sentence either.
    [Test]
    public async Task Reports_an_old_form_in_a_text_that_does_not_end_it()
    {
        const string code = "class C\n{\n    string M => \"constraint max(5)\";\n}\n";

        var (exitCode, converted, output) = Run("Code.cs", code);

        await Assert.That(output).Contains("without its entity");
        await Assert.That(converted).IsEqualTo(code);
        await Assert.That(exitCode).IsEqualTo(1);
    }

    // The compiler of the old forms took a word or a text after 'as', and no annotation takes an empty name.
    [Test]
    [Arguments("entity E { a: Int { constraint unique as 1; } }")]
    [Arguments("entity E { a: Int; constraint unique on (a) as 2; }")]
    [Arguments("entity E { a: Int { constraint unique as -; } }")]
    [Arguments("entity E { a: Int { constraint unique as \"\"; } }")]
    [Arguments("scalar S extending Int { constraint min(0) as 1.5; }")]
    public async Task Leaves_a_statement_whose_name_is_neither_a_word_nor_a_text(string old)
    {
        var (exitCode, converted, output) = Run("schema.goql", old);

        await Assert.That(converted).IsEqualTo(old);
        await Assert.That(output).Contains("after 'as'");
        await Assert.That(exitCode).IsEqualTo(1);
    }

    // '@check' without an expression is refused.
    [Test]
    [Arguments("entity E { a: Int; constraint check; }")]
    [Arguments("entity E { a: Int; constraint check(); }")]
    [Arguments("entity E { a: Int { constraint check(); } }")]
    public async Task Leaves_a_check_without_an_expression(string old)
    {
        var (exitCode, converted, output) = Run("schema.goql", old);

        await Assert.That(converted).IsEqualTo(old);
        await Assert.That(output).Contains("has no expression");
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    [Arguments(
        "entity E # why\ndb(\"t\") { a: Int; }",
        "@table(\"t\")\nentity E # why\n{ a: Int }"
    )]
    [Arguments(
        "entity E /* why */ db(\"t\") { a: Int; }",
        "@table(\"t\") entity E /* why */ { a: Int }"
    )]
    [Arguments("module m /* why */ db(\"s\");", "module m @schema(\"s\") /* why */ ")]
    [Arguments(
        "entity E db( /* why */ \"t\") { a: Int; }",
        "@table(\"t\") entity E /* why */ { a: Int }"
    )]
    [Arguments(
        "entity E db( # why\n  \"t\") { a: Int; }\n",
        "@table(\"t\")\nentity E # why\n{ a: Int }\n"
    )]
    [Arguments(
        "abstract entity E /* why */ db(\"t\") { a: Int; }",
        "abstract entity E /* why */ { a: Int; }"
    )]
    [Arguments("entity E /* why */ db(\"\") { a: Int; }", "entity E /* why */ { a: Int }")]
    public async Task Keeps_the_comments_around_a_database_name(string old, string expected)
    {
        var (_, converted) = Convert("schema.goql", old);

        await Assert.That(converted).IsEqualTo(expected);
    }

    // What a file that ends its lines with '\n' becomes, one that ends them with '\r' alone becomes too.
    [Test]
    [Arguments(
        "entity E {\n  a: Int;\n\n  # both\n  constraint unique on (a, b); # why\n  b: Int { constraint primary; }\n}\n"
    )]
    [Arguments(
        "module m db(\"s\");\n\nentity E db(\"t\") {\n  sku: String? {\n    # the code\n    constraint unique; # once\n  }\n\n  constraint check (sku != \"\");\n}\n"
    )]
    [Arguments("scalar S extending Int {\n  # why\n  constraint min(0);\n}\n")]
    public async Task Converts_a_file_that_ends_its_lines_with_a_carriage_return_alone(string old)
    {
        var (_, expected) = Convert("schema.goql", old);

        var (_, converted) = Convert("schema.goql", old.Replace('\n', '\r'));

        await Assert.That(converted).IsEqualTo(expected.Replace('\n', '\r'));
    }

    [Test]
    public async Task Counts_the_lines_that_end_in_a_carriage_return_alone()
    {
        var (_, _, output) = Run("schema.goql", "\r\rentity E { a: Int { constraint max; } }\r");

        await Assert.That(output).Contains("schema.goql:3:");
    }

    // A comment of C# or a fence of Markdown ends where its line does.
    [Test]
    [Arguments("Tests.cs", "// a\nvar a = \"entity E { a: Int { constraint min(0); } }\";\n")]
    [Arguments("guide.md", "Text\n```goql\nentity E { a: Int { constraint min(0); } }\n```\n")]
    public async Task Converts_the_GoodbQL_of_a_file_whose_lines_end_in_a_carriage_return(
        string name,
        string old
    )
    {
        var (_, converted) = Convert(name, old.Replace('\n', '\r'));

        await Assert.That(converted).Contains("a: Int @min(0)");
    }

    private const string SharedTarget =
        "entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } }\n";

    [Test]
    [Arguments("schema.goql", "student: Student(/* why */ tenant_id: tenant_id);")]
    [Arguments("schema.goql", "student: Student(\n  // the tenant\n  tenant_id: tenant_id\n);")]
    [Arguments("schema.goql", "student: Student(tenant_id: tenant_id /* why */)?;")]
    public async Task Leaves_a_shared_part_reference_that_holds_a_comment_and_lists_it(
        string name,
        string member
    )
    {
        var input =
            SharedTarget + $"entity Enrollment {{ id: Int @primary; tenant_id: Int; {member} }}\n";

        var (exitCode, converted, output) = Run(name, input);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted).IsEqualTo(input);
        await Assert
            .That(output)
            .Contains(
                $"{name}:2: shared-part reference 'Student(…)' left as it is: it holds a comment"
            );
    }

    [Test]
    [Arguments("Code.cs", "var a = 1;\nvar text = \"  s: S(t: t);\";\n")]
    [Arguments("guide.md", "Text\nWrite `s: S(t: t)` here.\n")]
    [Arguments("guide.md", "| a |\n| `s: S(t: t)` |\n")]
    [Arguments("llms.txt", "Text\nWrite `s: S?(t: t, u: u)` here.\n")]
    public async Task Lists_a_fragment_of_a_shared_part_reference_that_it_does_not_convert(
        string name,
        string input
    )
    {
        var (exitCode, converted, output) = Run(name, input);
        var (again, same, _) = Run(name, converted);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted).IsEqualTo(input);
        await Assert.That(output).Contains($"{name}:2: shared-part reference");
        await Assert.That(again).IsEqualTo(1);
        await Assert.That(same).IsEqualTo(input);
    }

    [Test]
    [Arguments("Code.cs", "var text = \"  titles: Titles(key: locale);\";\n")]
    [Arguments("Code.cs", "var text = \"  items: Set<Item>(owner: item);\";\n")]
    [Arguments("guide.md", "Write `s: S by (t shared, id)`, `name: String(8)` or `call(a: b)`.\n")]
    public async Task Says_nothing_of_what_only_looks_like_one(string name, string input)
    {
        var (exitCode, converted) = Convert(name, input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(input);
    }

    private static (int ExitCode, string Converted) Convert(string name, string text)
    {
        var (exitCode, converted, _) = Run(name, text);

        return (exitCode, converted);
    }

    private static (int ExitCode, string Converted, string Output) Run(string name, string text)
    {
        var (exitCode, converted, output) = Run(name, Encoding.UTF8.GetBytes(text));

        return (exitCode, Encoding.UTF8.GetString(converted), output);
    }

    private static (int ExitCode, byte[] Converted, string Output) Run(string name, byte[] content)
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllBytes(file, content);

            var start = new ProcessStartInfo("dotnet", [ConverterTool.Executable, file])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode is not (0 or 1))
            {
                throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
            }

            return (process.ExitCode, File.ReadAllBytes(file), output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    [Arguments(
        "mutation m(id: Int, name: String) {\n  insert Tag t { t.id = id t.name = name }\n  on conflict ignore\n}\n",
        "mutation m(id: Int, name: String) {\n  insert Tag t { t.id = id; t.name = name }\n  else discard\n}\n"
    )]
    [Arguments(
        "mutation m(id: Int, name: String) {\n  insert Tag t { t.id = id t.name = name }\n  on conflict (t.name) ignore\n}\n",
        "mutation m(id: Int, name: String) {\n  insert Tag t matched by t.name { t.id = id; t.name = name }\n  else discard\n}\n"
    )]
    [Arguments(
        "mutation m(id: Int, name: String) {\n  insert Tag t { t.id = id t.name = name }\n  on conflict (t.name) keep\n  returning t\n}\n",
        "mutation m(id: Int, name: String) {\n  insert Tag t matched by t.name { t.id = id; t.name = name }\n  else keep\n  returning t\n}\n"
    )]
    [Arguments(
        "entity Tag {\n  id: Int @primary;\n  name: String;\n}\nmutation m(id: Int, name: String) {\n  insert Tag t { t.id = id t.name = name }\n  on conflict (t.id) update { t.name = name }\n}\n",
        "entity Tag {\n  id: Int @primary\n  name: String\n}\nmutation m(id: Int, name: String) {\n  insert Tag t matched by t.id { t.id = id; t.name = name }\n  else update same\n}\n"
    )]
    [Arguments(
        "mutation m(id: Int, code: String, live: Bool) {\n  insert Tag t { t.id = id t.code = code t.live = live }\n  on conflict (t.code) where t.live == true update { t.live = live }\n}\n",
        "mutation m(id: Int, code: String, live: Bool) {\n  insert Tag t matched by t.code where t.live == true { t.id = id; t.code = code; t.live = live }\n  else update { t.live = live }\n}\n"
    )]
    [Arguments(
        "entity Tag {\n  id: Int @primary;\n  name: String;\n}\nmutation m(rows: List<Row>) {\n  insert Tag t from row in rows { t.id = row.id t.name = row.name }\n  # keep comments between clauses\n  on conflict (t.id) update { t.name = row.name }\n}\n",
        "entity Tag {\n  id: Int @primary\n  name: String\n}\nmutation m(rows: List<Row>) {\n  insert Tag t from row in rows matched by t.id { t.id = row.id; t.name = row.name }\n  # keep comments between clauses\n  else update same\n}\n"
    )]
    [Arguments(
        "mutation m(id: Int, name: String) {\n  insert Tag t { t.id = id t.name = name }\n  on conflict (t.id) update /* keep comment */ { t.name = name }\n}\n",
        "mutation m(id: Int, name: String) {\n  insert Tag t matched by t.id { t.id = id; t.name = name }\n  else update /* keep comment */ { t.name = name }\n}\n"
    )]
    public async Task Rewrites_on_conflict_to_matched_by_and_else_preserving_comments(
        string before,
        string expected
    )
    {
        var (code, bytes, output) = Run(".goql", Encoding.UTF8.GetBytes(before));

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(Encoding.UTF8.GetString(bytes)).IsEqualTo(expected);
        await Assert.That(output).DoesNotContain("left as it was");
    }

    [Test]
    [Arguments(
        "entity Page {\n  id: Int @primary;\n  path: String @unique;\n  first_visit: Int;\n  last_visit: Int;\n  visits: Int;\n}\nmutation m(id: Int, path: String, at: Int) {\n  insert Page p {\n    p.id = id\n    p.path = path\n    p.first_visit = at\n    p.last_visit = at\n    p.visits = 1\n  }\n  on conflict (p.path) update {\n    p.last_visit = at\n    p.visits += 1\n  }\n}\n",
        "entity Page {\n  id: Int @primary\n  path: String @unique\n  first_visit: Int\n  last_visit: Int\n  visits: Int\n}\nmutation m(id: Int, path: String, at: Int) {\n  insert Page p matched by p.path {\n    p.id = id\n    p.path = path\n    p.first_visit = at\n    p.last_visit = at\n    p.visits = 1\n  }\n  else update {\n    p.last_visit = at\n    p.visits += 1\n  }\n}\n"
    )]
    [Arguments(
        "entity Item {\n  id: Int @primary;\n  name: String;\n  price: Int;\n}\nmutation m(id: Int, name: String, price: Int) {\n  insert Item i {\n    i.id = id\n    i.name = name\n    i.price = price\n  }\n  on conflict (i.id) update {\n    i.name = name\n    i.price = price\n  }\n}\n",
        "entity Item {\n  id: Int @primary\n  name: String\n  price: Int\n}\nmutation m(id: Int, name: String, price: Int) {\n  insert Item i matched by i.id {\n    i.id = id\n    i.name = name\n    i.price = price\n  }\n  else update same\n}\n"
    )]
    public async Task Rewrites_on_conflict_update_with_same_when_shorter_and_equivalent(
        string before,
        string expected
    )
    {
        var (code, bytes, output) = Run(".goql", Encoding.UTF8.GetBytes(before));

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(Encoding.UTF8.GetString(bytes)).IsEqualTo(expected);
        await Assert.That(output).DoesNotContain("left as it was");
    }

    // The update assigns the key, which 'same' would leave out: the build says it (ORM592) once it is written.
    [Test]
    [Arguments("", "Tag")]
    [Arguments("entity Tag { email: String @primary; }\n", "other.Tag")]
    [Arguments("entity Tag { email: String; }\n", "Tag")]
    public async Task Keeps_the_assignments_of_an_update_when_the_key_is_not_seen(
        string declared,
        string entity
    )
    {
        var before =
            declared
            + $"mutation m(id: Int, email: String, name: String) {{\n  insert {entity} t {{ t.id = id t.email = email t.name = name }}\n  on conflict (t.email) update {{ t.id = id t.name = name }}\n}}\n";

        var (code, converted, _) = Run(".goql", before);

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(converted).Contains("else update { t.id = id; t.name = name }");
    }

    [Test]
    [Arguments("var a = \"on conflict ignore: writes nothing\";", 0)]
    [Arguments("var a = \"on conflict (t.name) ignore\";", 1)]
    [Arguments("var a = \"on conflict ignore\";", 1)]
    [Arguments("var a = \"on conflict ignore }\";", 1)]
    public async Task Words_of_a_string_are_no_clause_and_a_piece_of_one_is_said(
        string code,
        int expected
    )
    {
        var (exitCode, converted) = Convert("Tests.cs", code);

        await Assert.That(exitCode).IsEqualTo(expected);
        await Assert.That(converted).IsEqualTo(code);
    }

    // 079: annotations before a sized optional member or a sized scalar move past the size and '?'.
    [Test]
    [Arguments(
        "entity Tag { @unique code: String(8)?; @min(0) price: Decimal(10, 2)?; }\n",
        "entity Tag { code: String(8)? @unique; price: Decimal(10, 2)? @min(0) }\n"
    )]
    [Arguments(
        "@min_length(1) scalar Code extending String(8);\n",
        "scalar Code extending String(8) @min_length(1)\n"
    )]
    [Arguments(
        "entity Tag {\n  id: Int @primary;\n  code: String @length(8) @unique;\n}\nmutation m(id: Int, code: String) {\n  insert Tag t { t.id = id t.code = code }\n  on conflict (t.id) update { t.code = code }\n}\n",
        "entity Tag {\n  id: Int @primary\n  code: String @length(8, 8) @unique\n}\nmutation m(id: Int, code: String) {\n  insert Tag t matched by t.id { t.id = id; t.code = code }\n  else update same\n}\n"
    )]
    public async Task Moves_annotations_past_sized_types_and_rewrites_lengths_with_on_conflict(
        string before,
        string expected
    )
    {
        var (code, converted, output) = Run("schema.goql", before);

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
        await Assert.That(output).DoesNotContain("left as it was");
    }

    [Test]
    [Arguments(
        "@table(\"bookings\")\n@unique(room_code, starts_at)\n@check(starts_at < ends_at)\n@unique(email)\nentity Booking {\n  id: Int @primary;\n  email: String;\n  room_code: String;\n  starts_at: Int;\n  ends_at: Int;\n}\n",
        "@table(\"bookings\")\nentity Booking {\n  id: Int @primary\n  email: String @unique\n  room_code: String\n  starts_at: Int\n  ends_at: Int\n\n  rules {\n    unique(room_code, starts_at)\n    check(starts_at < ends_at)\n  }\n}\n"
    )]
    [Arguments(
        "@unique(owner)\n@index(owner)\nentity Profile {\n  id: Int @primary;\n  owner: User;\n}\n",
        "entity Profile {\n  id: Int @primary\n  owner: User @unique @index\n}\n"
    )]
    [Arguments(
        "entity E {\n  id: Int @primary;\n  email: String @unique(where: active);\n  code: String @postgres::index(include: (email));\n  tags: List<String> @postgres::index(using: \"gin\");\n  active: Bool;\n}\n",
        "entity E {\n  id: Int @primary\n  email: String\n  code: String\n  tags: List<String> @postgres::index(using: \"gin\")\n  active: Bool\n\n  rules {\n    unique(email, where: active)\n    postgres::index(code, include: (email))\n  }\n}\n"
    )]
    [Arguments(
        "create @table(\"t\") @unique(a, b) entity E {\n  id: Int @primary;\n  a: Int;\n  b: Int;\n}\nalter entity E {\n  add @unique(a, b);\n  remove @unique(a, b);\n  adopt @index(a, b);\n  remove @table;\n}\n",
        "create @table(\"t\") entity E {\n  id: Int @primary\n  a: Int\n  b: Int\n\n  rules {\n    unique(a, b)\n  }\n}\nalter entity E {\n  add unique(a, b)\n  remove unique(a, b)\n  adopt index(a, b)\n  remove @table\n}\n"
    )]
    public async Task Rewrites_entity_rules_to_085_form_idempotently(string old, string expected)
    {
        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, again) = Convert("schema.goql", converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(again).IsEqualTo(expected);
    }

    [Test]
    public async Task Puts_the_rules_of_an_entity_of_one_line_in_lines_of_their_own()
    {
        var (code, converted) = Convert(
            "schema.goql",
            "@unique(a, b)\n  entity E { a: Int; b: Int }\n"
        );

        await Assert.That(code).IsEqualTo(0);

        await Assert
            .That(converted)
            .IsEqualTo(
                "  entity E { a: Int; b: Int\n    rules {\n      unique(a, b)\n    }\n  }\n"
            );
    }

    [Test]
    [Arguments(
        "@unique(a, b)\n@unique(b)\nentity E { a: Int; b: Int}\n",
        "entity E { a: Int; b: Int @unique\n  rules {\n    unique(a, b)\n  }\n}\n"
    )]
    [Arguments(
        "@unique(a, b)\n\tentity E { a: Int; b: Int }\n",
        "\tentity E { a: Int; b: Int\n\t\trules {\n\t\t\tunique(a, b)\n\t\t}\n\t}\n"
    )]
    [Arguments(
        "@unique(a, b)\r\nentity E { a: Int; b: Int }\r\n",
        "entity E { a: Int; b: Int\r\n  rules {\r\n    unique(a, b)\r\n  }\r\n}\r\n"
    )]
    public async Task Breaks_the_new_rules_block_of_an_entity_of_one_line_as_its_file_is_written(
        string before,
        string expected
    )
    {
        var (code, converted) = Convert("schema.goql", before);

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Adds_no_line_to_a_string_of_C_sharp()
    {
        var (code, converted) = Convert(
            "Code.cs",
            "var a = \"\"\"\n    @unique(a, b)\n    entity E { a: Int; b: Int }\n    \"\"\";"
        );

        await Assert.That(code).IsEqualTo(0);
        await Assert.That(converted).Contains("b: Int; rules { unique(a, b) } }");
    }

    // The commas of a list are not those of the arguments of the check.
    [Test]
    [Arguments("state in [\"a\", \"b\"] || ended_at is null")]
    [Arguments("state not in [\"a\", \"b\"] || ended_at is null")]
    [Arguments("ended_at is null || state in [\"a\", \"b\"]")]
    [Arguments("state in [\"a\", \"b\"] && state != \"c\" || ended_at is null")]
    public async Task Puts_a_check_of_two_members_in_the_rules_whatever_its_list_has(
        string condition
    )
    {
        var (code, converted) = Convert(
            "schema.goql",
            $"@check({condition}, name: \"two\")\nentity Job {{\n  state: String\n  ended_at: Int?\n}}\n"
        );

        await Assert.That(code).IsEqualTo(0);

        await Assert
            .That(converted)
            .IsEqualTo(
                "entity Job {\n  state: String\n  ended_at: Int?\n\n  rules {\n    "
                    + $"check({condition}, name: \"two\")\n  }}\n}}\n"
            );
    }

    [Test]
    [Arguments("state in [\"a\", \"b\"]")]
    [Arguments("state not in [\"a\", \"b\"]")]
    public async Task Moves_a_check_of_one_member_with_a_list_to_it(string condition)
    {
        var (code, converted) = Convert(
            "schema.goql",
            $"@check({condition}, name: \"one\")\nentity Job {{\n  state: String\n}}\n"
        );

        await Assert.That(code).IsEqualTo(0);

        await Assert
            .That(converted)
            .IsEqualTo($"entity Job {{\n  state: String @check({condition}, name: \"one\")\n}}\n");
    }

    [Test]
    [Arguments(
        "schema.goql",
        "@check(price > 0)\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "entity Item {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"item_check\")\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "@table(\"goods\")\n@check(price > 0)\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "@table(\"goods\")\nentity Item {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"goods_check\")\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "@table(\"goods\", schema: \"shop\")\n@postgres::check(price > 0)\n@sqlite::check(\"price > 0\")\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "@table(\"goods\", schema: \"shop\")\nentity Item {\n  id: Int @primary\n  price: Int @postgres::check(price > 0, name: \"goods_check\") @sqlite::check(\"price > 0\", name: \"goods_check\")\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "@table(schema: \"shop\")\n@check(price > 0)\nentity OrderItem {\n  id: Int @primary;\n  price: Int;\n}\n",
        "@table(schema: \"shop\")\nentity OrderItem {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"order_item_check\")\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "entity Item {\n  id: Int @primary;\n  price: Int;\n\n  rules {\n    check(price > 0);\n  }\n}\n",
        "entity Item {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"item_check\")\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "@check(price > 0, name: \"pos\")\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "entity Item {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"pos\")\n}\n"
    )]
    [Arguments(
        "0001_init.goml",
        "create @check(price > 0) entity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "create entity Item {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"item_check\")\n}\n"
    )]
    [Arguments(
        "0001_init.goml",
        "adopt @table(\"goods\") @check(price > 0) entity shop.Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "adopt @table(\"goods\") entity shop.Item {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"goods_check\")\n}\n"
    )]
    [Arguments(
        "0001_init.goml",
        "external @check(price > 0) entity shop.OrderItem {\n  id: Int @primary;\n  price: Int;\n}\n",
        "external entity shop.OrderItem {\n  id: Int @primary\n  price: Int @check(price > 0, name: \"order_item_check\")\n}\n"
    )]
    [Arguments(
        "0001_init.goml",
        "create entity Item {\n  id: Int @primary,\n  price: Int;\n\n  rules {\n    check(price > 0);\n  }\n}\n",
        "create entity Item {\n  id: Int @primary\n  price: Int\n\n  rules {\n    check(price > 0)\n  }\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "@check(price > 0, name: \"pos\")\ntrait Priced {\n  price: Int;\n}\n",
        "trait Priced {\n  price: Int @check(price > 0, name: \"pos\")\n}\n"
    )]
    [Arguments(
        "schema.goql",
        "@check(min_price <= max_price)\nabstract entity Priced {\n  min_price: Int;\n  max_price: Int;\n}\n",
        "abstract entity Priced {\n  min_price: Int\n  max_price: Int\n\n  rules {\n    check(min_price <= max_price)\n  }\n}\n"
    )]
    public async Task Writes_previous_sql_name_when_moving_unnamed_check_to_member(
        string fileName,
        string old,
        string expected
    )
    {
        var (exitCode, converted, output) = Run(fileName, old);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).DoesNotContain("left");
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, again, _) = Run(fileName, converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(again).IsEqualTo(expected);
    }

    [Test]
    [Arguments(
        "entity Student { id: Uuid @primary; tenant_id: Uuid; rules { unique(tenant_id, id); } }\nentity Enrollment { id: Uuid @primary; tenant_id: Uuid; org_id: Uuid; student: Student(tenant_id: tenant_id) @when_deleted(delete); other: Student(tenant_id: org_id)?; }\n",
        "entity Student { id: Uuid @primary; tenant_id: Uuid; rules { unique(tenant_id, id) } }\nentity Enrollment { id: Uuid @primary; tenant_id: Uuid; org_id: Uuid; student: Student by (tenant_id shared, id) @when_deleted(delete); other: Student? by (tenant_id shared with org_id, id) }\n"
    )]
    [Arguments(
        "entity Grade { tenant_id: Int; enrollment: Enrollment; rules { primary(tenant_id, enrollment.id); } }\nentity Remark { id: Int @primary; tenant_id: Int; grade: Grade(tenant_id: tenant_id); }\n",
        "entity Grade { tenant_id: Int; enrollment: Enrollment; rules { primary(tenant_id, enrollment.id) } }\nentity Remark { id: Int @primary; tenant_id: Int; grade: Grade by (tenant_id shared, enrollment.id) }\n"
    )]
    [Arguments(
        "alias Titles = Map<String, Title>;\nentity Title { id: Int @primary; locale: String; }\nentity Order { id: Int @primary; }\nentity Shelf { owner: Int; id: Int; rules { primary(owner, id); } }\nentity Book { id: Int @primary; owner: Int; titles: Titles(key: locale); bad: Order(owner: id); shelf: Shelf(owner: owner); }\n",
        "alias Titles = Map<String, Title>\nentity Title { id: Int @primary; locale: String }\nentity Order { id: Int @primary }\nentity Shelf { owner: Int; id: Int; rules { primary(owner, id) } }\nentity Book { id: Int @primary; owner: Int; titles: Titles(key: locale); bad: Order(owner: id); shelf: Shelf by (owner shared, id) }\n"
    )]
    [Arguments(
        "create module school;\ncreate entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id); } }\ncreate entity Enrollment { id: Int @primary; tenant_id: Int; student: Student(tenant_id: tenant_id)?; }\nalter entity Enrollment { alter student: Student(tenant_id: tenant_id); }\n",
        "create module school\ncreate entity Student { id: Int @primary; tenant_id: Int; rules { unique(tenant_id, id) } }\ncreate entity Enrollment { id: Int @primary; tenant_id: Int; student: Student? by (tenant_id shared, id) }\nalter entity Enrollment { alter student: Student by (tenant_id shared, id) }\n"
    )]
    public async Task Rewrites_shared_part_references_to_086_form_idempotently(
        string old,
        string expected
    )
    {
        var (exitCode, converted) = Convert("schema.goql", old);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, again) = Convert("schema.goql", converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(again).IsEqualTo(expected);
    }

    [Test]
    public async Task Truncates_and_hashes_long_table_name_like_ConstraintNames_when_moving_check()
    {
        var longTable = new string('a', 60);

        var expectedName = Goodb.SourceGeneration.Schema.ConstraintNames.OfEntity(
            Goodb.SourceGeneration.Parsing.ConstraintKind.Check,
            longTable,
            []
        );

        var old =
            $"@table(\"{longTable}\")\n@check(price > 0)\nentity Item {{\n  id: Int @primary;\n  price: Int;\n}}\n";

        var (exitCode, converted, _) = Run("schema.goql", old);

        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(converted)
            .Contains($"price: Int @check(price > 0, name: \"{expectedName}\")");
    }

    [Test]
    [Arguments(
        "@check(price > 0)\nabstract entity Priced {\n  price: Int;\n}\n",
        "@check(price > 0)"
    )]
    [Arguments(
        "abstract entity Priced {\n  price: Int;\n\n  rules {\n    check(price > 0);\n  }\n}\n",
        "check(price > 0)"
    )]
    [Arguments("@check(price > 0)\ntrait Priced {\n  price: Int;\n}\n", "@check(price > 0)")]
    [Arguments(
        "trait Priced {\n  price: Int;\n\n  rules {\n    check(price > 0);\n  }\n}\n",
        "check(price > 0)"
    )]
    [Arguments(
        "@table(bad)\n@check(price > 0)\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "@check(price > 0)"
    )]
    [Arguments(
        "@table(\"a\")\n@table(\"b\")\n@check(price > 0)\nentity Item {\n  id: Int @primary;\n  price: Int;\n}\n",
        "@check(price > 0)"
    )]
    public async Task Reports_and_does_not_move_unnamed_check_when_table_name_is_uncertain(
        string old,
        string checkText
    )
    {
        var (exitCode, converted, output) = Run("schema.goql", old);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted).IsEqualTo(old);
        await Assert.That(output).Contains(checkText);
    }

    [Test]
    public async Task Uses_verbatim_convention_from_lock_and_csproj_and_flags_uncertain_convention()
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-naming-");

        try
        {
            var migrationsDir = Directory.CreateDirectory(
                Path.Combine(directory.FullName, "migrations")
            );

            File.WriteAllText(
                Path.Combine(migrationsDir.FullName, "migrations.lock"),
                "goodb-migrations 1 naming=verbatim\n"
            );

            var goml = Path.Combine(migrationsDir.FullName, "0001_init.goml");

            File.WriteAllText(
                goml,
                "create @check(price > 0) entity OrderItem {\n  id: Int @primary;\n  price: Int;\n}\n"
            );

            var (gomlExit, gomlOutput) = RunPath(goml);

            await Assert.That(gomlExit).IsEqualTo(0);
            await Assert.That(gomlOutput).DoesNotContain("left");

            await Assert
                .That(File.ReadAllText(goml))
                .Contains("price: Int @check(price > 0, name: \"OrderItem_check\")");

            var projectDir = Directory.CreateDirectory(Path.Combine(directory.FullName, "proj"));

            File.WriteAllText(
                Path.Combine(projectDir.FullName, "App.csproj"),
                "<Project><PropertyGroup><GoodbNamingConvention>verbatim</GoodbNamingConvention></PropertyGroup></Project>"
            );

            var goql = Path.Combine(projectDir.FullName, "app.goql");

            File.WriteAllText(
                goql,
                "@check(price > 0)\nentity OrderItem {\n  id: Int @primary;\n  price: Int;\n}\n"
            );

            var (goqlExit, _) = RunPath(goql);

            await Assert.That(goqlExit).IsEqualTo(0);

            await Assert
                .That(File.ReadAllText(goql))
                .Contains("price: Int @check(price > 0, name: \"OrderItem_check\")");

            var uncertainDir = Directory.CreateDirectory(
                Path.Combine(directory.FullName, "uncertain")
            );

            File.WriteAllText(
                Path.Combine(uncertainDir.FullName, "App.csproj"),
                "<Project><PropertyGroup><GoodbNamingConvention>$(Conv)</GoodbNamingConvention></PropertyGroup></Project>"
            );

            var uncertainGoql = Path.Combine(uncertainDir.FullName, "app.goql");

            const string uncertainText =
                "@check(price > 0)\nentity OrderItem {\n  id: Int @primary;\n  price: Int;\n}\n";

            File.WriteAllText(uncertainGoql, uncertainText);

            var (uncertainExit, uncertainOutput) = RunPath(uncertainGoql);

            await Assert.That(uncertainExit).IsEqualTo(1);
            await Assert.That(File.ReadAllText(uncertainGoql)).IsEqualTo(uncertainText);
            await Assert.That(uncertainOutput).Contains("@check(price > 0)");

            var explicitTableGoql = Path.Combine(uncertainDir.FullName, "explicit.goql");

            File.WriteAllText(
                explicitTableGoql,
                "@table(\"goods\")\n@check(price > 0)\nentity OrderItem {\n  id: Int @primary;\n  price: Int;\n}\n"
            );

            var (explicitExit, _) = RunPath(explicitTableGoql);

            await Assert.That(explicitExit).IsEqualTo(0);

            await Assert
                .That(File.ReadAllText(explicitTableGoql))
                .Contains("price: Int @check(price > 0, name: \"goods_check\")");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A null expected name says that the check is left, with a note.
    [Test]
    // Directory.Build.props of a parent folder, and Directory.Build.targets.
    [Arguments("<Project />", Verbatim, null, "Item_check")]
    [Arguments("<Project />", null, Verbatim, "Item_check")]
    // The files disagree.
    [Arguments(SnakeCase, Verbatim, null, null)]
    // Nothing says a value.
    [Arguments("<Project />", "<Project />", null, "item_check")]
    [Arguments("<Project Sdk=\"Microsoft.NET.Sdk\" />", null, null, "item_check")]
    // An import may say it, unless a value is said beside it.
    [Arguments("<Project><Import Project=\"../Shared.props\" /></Project>", null, null, null)]
    [Arguments("<Project />", "<Project><Import Project=\"Shared.props\" /></Project>", null, null)]
    [Arguments(
        "<Project><Import Project=\"../Shared.props\" /></Project>",
        Verbatim,
        null,
        "Item_check"
    )]
    // A condition on the property or around it.
    [Arguments(
        "<Project><PropertyGroup Condition=\"'$(Major)' > '1'\"><GoodbNamingConvention>verbatim</GoodbNamingConvention></PropertyGroup></Project>",
        null,
        null,
        null
    )]
    [Arguments(
        "<Project><PropertyGroup><GoodbNamingConvention Condition=\"'$(Major)' > '1'\">verbatim</GoodbNamingConvention></PropertyGroup></Project>",
        null,
        null,
        null
    )]
    [Arguments(
        "<Project><Choose><When Condition=\"'$(Major)' > '1'\"><PropertyGroup><GoodbNamingConvention>verbatim</GoodbNamingConvention></PropertyGroup></When></Choose></Project>",
        null,
        null,
        null
    )]
    // The old namespace of MSBuild, and a file that is not XML.
    [Arguments(
        "<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\"><PropertyGroup><GoodbNamingConvention>verbatim</GoodbNamingConvention></PropertyGroup></Project>",
        null,
        null,
        "Item_check"
    )]
    [Arguments("<Project>", null, null, null)]
    // No project: the Directory.Build files alone are asked.
    [Arguments(null, Verbatim, null, "Item_check")]
    public async Task Reads_the_naming_convention_from_the_project_files(
        string? project,
        string? props,
        string? targets,
        string? expectedName
    )
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-props-");

        try
        {
            // The search for the files stops here, whatever stands above the temporary folder.
            Directory.CreateDirectory(Path.Combine(directory.FullName, ".git"));

            var projectDir = Directory.CreateDirectory(Path.Combine(directory.FullName, "src/App"));
            var goql = Path.Combine(projectDir.FullName, "app.goql");

            (string Path, string? Text)[] files =
            [
                (Path.Combine(projectDir.FullName, "App.csproj"), project),
                (Path.Combine(directory.FullName, "Directory.Build.props"), props),
                (Path.Combine(directory.FullName, "Directory.Build.targets"), targets),
                (goql, UnnamedCheckEntity),
            ];

            foreach (var (path, text) in files)
            {
                if (text is not null)
                {
                    File.WriteAllText(path, text);
                }
            }

            var (exitCode, output) = RunPath(goql);
            var converted = File.ReadAllText(goql);

            await Assert.That(exitCode).IsEqualTo(expectedName is null ? 1 : 0);

            if (expectedName is null)
            {
                await Assert.That(converted).IsEqualTo(UnnamedCheckEntity);
                await Assert.That(output).Contains("@check(price > 0)");
            }
            else
            {
                await Assert
                    .That(converted)
                    .Contains($"price: Int @check(price > 0, name: \"{expectedName}\")");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Preserves_schema_escaping_in_explicit_table_name_and_uncertain_at_rule()
    {
        // GoodbQL schema strings decode only \" and keep literal backslashes untouched.
        const string escapedTable = """
            @table("a\\b\"c")
            @check(price > 0)
            entity Item {
              id: Int @primary;
              price: Int;
            }
            """;

        var (exitCode, converted, _) = Run("schema.goql", escapedTable);

        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(converted)
            .Contains("price: Int @check(price > 0, name: \"a\\\\b\\\"c_check\")");

        // An uncertain @-prefixed rule inside rules { ... } keeps its '@' even when another rule in the same block is rewritten.
        const string mixedRules = """
            abstract entity Priced {
              price: Int;
              code: String;

              rules {
                @check(price > 0);
                @unique(code);
              }
            }
            """;

        var (mixedExit, mixedConverted, mixedOutput) = Run("schema.goql", mixedRules);

        await Assert.That(mixedExit).IsEqualTo(1);
        await Assert.That(mixedOutput).Contains("@check(price > 0)");
        await Assert.That(mixedConverted).Contains("@check(price > 0);");
        await Assert.That(mixedConverted).Contains("code: String @unique;");
    }

    [Test]
    [Arguments("OrderItem")]
    [Arguments("HTTPServer")]
    [Arguments("UserID")]
    [Arguments("OAuth2Token")]
    public async Task Matches_NamingConventions_ToSnakeCase_when_moving_unnamed_check(
        string entityName
    )
    {
        var expected = Goodb.SourceGeneration.Schema.ConstraintNames.OfEntity(
            Goodb.SourceGeneration.Parsing.ConstraintKind.Check,
            Goodb.SourceGeneration.Emit.NamingConventions.Resolve(
                entityName,
                nameOverride: null,
                Goodb.SourceGeneration.Emit.NamingConvention.SnakeCase
            ),
            []
        );

        var old =
            $"@check(price > 0)\nentity {entityName} {{\n  id: Int @primary;\n  price: Int;\n}}\n";

        var (exitCode, converted, _) = Run("schema.goql", old);

        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(converted)
            .Contains($"price: Int @check(price > 0, name: \"{expected}\")");
    }

    [Test]
    [Arguments("verbatim", "OrderItem_check")]
    // A value that only MSBuild could work out leaves the check, with a note.
    [Arguments("$(Convention)", null)]
    public async Task Names_a_check_in_a_CSharp_file_by_the_convention_of_its_project(
        string convention,
        string? expectedName
    )
    {
        const string text =
            "const string S = \"@check(price > 0) entity OrderItem { id: Int @primary; price: Int; }\";\n";

        var directory = Directory.CreateTempSubdirectory("goodb-convert-csharp-");

        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, ".git"));

            File.WriteAllText(
                Path.Combine(directory.FullName, "Directory.Build.props"),
                $"<Project><PropertyGroup><GoodbNamingConvention>{convention}</GoodbNamingConvention></PropertyGroup></Project>"
            );

            var csharp = Path.Combine(directory.FullName, "Schema.cs");

            File.WriteAllText(csharp, text);

            var (exitCode, output) = RunPath(csharp);
            var converted = File.ReadAllText(csharp);

            await Assert.That(exitCode).IsEqualTo(expectedName is null ? 1 : 0);

            if (expectedName is null)
            {
                await Assert.That(converted).IsEqualTo(text);
                await Assert.That(output).Contains("@check(price > 0)");
            }
            else
            {
                await Assert
                    .That(converted)
                    .Contains($"price: Int @check(price > 0, name: \\\"{expectedName}\\\")");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static (int ExitCode, string Output) RunPath(string file)
    {
        var start = new ProcessStartInfo("dotnet", [ConverterTool.Executable, file])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode is not (0 or 1))
        {
            throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
        }

        return (process.ExitCode, output);
    }

    [Test]
    public async Task Leaves_shared_part_reference_whose_target_is_not_visible_with_a_note()
    {
        const string input =
            "entity Enrollment { id: Int @primary; tenant_id: Int; student: Student(tenant_id: tenant_id); }\n";

        var (exitCode, converted) = Convert("schema.goql", input);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted).IsEqualTo(input);
    }

    [Test]
    public async Task Rewrites_shared_part_reference_through_entity_alias_and_leaves_collection_aliases()
    {
        const string input = """
            module school;

            entity Student {
              id: Uuid @primary;
              school: Uuid;

              rules {
                unique(school, id);
              }
            }

            entity Tag {
              id: Uuid @primary;
              name: String;
            }

            alias Pupil = Student;
            alias Tags = Set<Tag>;

            entity Enrollment {
              id: Uuid @primary;
              tenant: Uuid;
              student: Pupil(school: tenant)?;
              tags: Tags(order: name);
            }
            """;

        const string expected = """
            module school

            entity Student {
              id: Uuid @primary
              school: Uuid

              rules {
                unique(school, id)
              }
            }

            entity Tag {
              id: Uuid @primary
              name: String
            }

            alias Pupil = Student
            alias Tags = Set<Tag>

            entity Enrollment {
              id: Uuid @primary
              tenant: Uuid
              student: Pupil? by (school shared with tenant, id)
              tags: Tags(order: name)
            }
            """;

        var (exitCode, converted) = Convert("schema.goql", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Shared_reference_before_alter_in_same_migration_uses_pre_alter_target_key()
    {
        const string input = """
            create module school;

            create entity Student {
              id: Int @primary;
              tenant_id: Int;

              rules {
                unique(tenant_id, id);
              }
            }

            create entity Enrollment {
              id: Int @primary;
              tenant_id: Int;
              student: Student(tenant_id: tenant_id);
            }

            alter entity Student {
              rename id to student_id;
            }

            create entity LaterEnrollment {
              id: Int @primary;
              tenant_id: Int;
              student: Student(tenant_id: tenant_id);
            }
            """;

        const string expected = """
            create module school

            create entity Student {
              id: Int @primary
              tenant_id: Int

              rules {
                unique(tenant_id, id)
              }
            }

            create entity Enrollment {
              id: Int @primary
              tenant_id: Int
              student: Student by (tenant_id shared, id)
            }

            alter entity Student {
              rename id to student_id
            }

            create entity LaterEnrollment {
              id: Int @primary
              tenant_id: Int
              student: Student by (tenant_id shared, student_id)
            }
            """;

        var (exitCode, converted) = Convert("0001_init.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Dotted_shared_part_in_removed_form_is_rewritten_when_key_matches_and_noted_otherwise()
    {
        const string matchingInput = """
            module app;

            entity Parent {
              id: Int @primary;
            }

            entity Mid {
              parent: Parent;
              code: String;

              rules {
                primary(parent.id, code);
              }
            }

            entity Leaf {
              id: Int @primary;
              parent_id: Int;
              mid: Mid(parent.id: parent_id);
            }
            """;

        const string matchingExpected = """
            module app

            entity Parent {
              id: Int @primary
            }

            entity Mid {
              parent: Parent
              code: String

              rules {
                primary(parent.id, code)
              }
            }

            entity Leaf {
              id: Int @primary
              parent_id: Int
              mid: Mid by (parent.id shared with parent_id, code)
            }
            """;

        var (matchExit, matchConverted) = Convert("app.goql", matchingInput);

        await Assert.That(matchExit).IsEqualTo(0);
        await Assert.That(matchConverted).IsEqualTo(matchingExpected);

        const string unknownKeyInput = """
            module app;

            entity Parent {
              tenant_id: Int;
              id: Int;

              rules {
                primary(tenant_id, id);
              }
            }

            entity Mid {
              parent: Parent;
              code: String;

              rules {
                primary(parent, code);
              }
            }

            entity Leaf {
              id: Int @primary;
              parent_id: Int;
              mid: Mid(parent.id: parent_id);
            }
            """;

        var (noteExit, noteConverted) = Convert("unknown.goql", unknownKeyInput);

        await Assert.That(noteExit).IsEqualTo(1);
        await Assert.That(noteConverted).IsEqualTo(unknownKeyInput);
    }

    [Test]
    public async Task Rewrites_migration_data_statement_reference_writes_and_comparisons_preserving_null_and_copies()
    {
        const string input = """
            create module app;

            create entity Person {
              id: Int @primary;
            }

            create entity Room {
              id: Int @primary;
              tenant_id: Int;
              code: String;

              rules {
                unique(tenant_id, code);
              }
            }

            create entity Task {
              id: Int @primary;
              tenant_id: Int;
              boss: Person?;
              backup: Person?;
              room: Room by (tenant_id shared, code);
              note: String?;
            }

            insert Person p { p.id = 1; };
            insert Task t { t.id = 1; t.tenant_id = 1; t.boss = 1; t.backup = null; t.room = "A1"; };
            insert Task t matched by t.id { t.id = 1; t.tenant_id = 1; t.boss = 1; t.room = "A1"; }
              else update { t.boss = 2; t.room = "B2"; };
            update Task t where t.boss == 1 set { t.boss = t.backup; t.note = "copied"; };
            update Task t where t.boss is null set { t.boss ??= 1; };
            delete Task t where t.room == "B2";
            """;

        const string expected = """
            create module app

            create entity Person {
              id: Int @primary
            }

            create entity Room {
              id: Int @primary
              tenant_id: Int
              code: String

              rules {
                unique(tenant_id, code)
              }
            }

            create entity Task {
              id: Int @primary
              tenant_id: Int
              boss: Person?
              backup: Person?
              room: Room by (tenant_id shared, code)
              note: String?
            }

            insert Person p { p.id = 1 }
            insert Task t { t.id = 1; t.tenant_id = 1; t.boss.id = 1; t.backup = null; t.room.code = "A1" }
            insert Task t matched by t.id { t.id = 1; t.tenant_id = 1; t.boss.id = 1; t.room.code = "A1" }
              else update { t.boss.id = 2; t.room.code = "B2" }
            update Task t where t.boss.id == 1 set { t.boss = t.backup; t.note = "copied" }
            update Task t where t.boss is null set { t.boss.id ??= 1 }
            delete Task t where t.room.code == "B2"
            """;

        var (exitCode, converted) = Convert("0001_seed.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, secondConverted) = Convert("0001_seed.goml", converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(secondConverted).IsEqualTo(expected);
    }

    [Test]
    public async Task Rewrites_migration_data_statements_across_files_leaving_earlier_files_untouched()
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-mig-");

        try
        {
            const string initText = """
                create module app;
                create entity app.Person { id: Int @primary; }
                create entity app.Task { id: Int @primary; boss: Person?; }
                """;

            const string seedText = """
                module app;
                insert Person p { p.id = 1; }
                insert Task t { t.id = 1; t.boss = 1; }
                alter entity Task { rename boss to lead; }
                update Task t where t.lead == 1 set { t.lead = 2; }
                """;

            var initPath = Path.Combine(directory.FullName, "0001_init.goml");
            var seedPath = Path.Combine(directory.FullName, "0002_seed.goml");
            File.WriteAllText(initPath, initText);
            File.WriteAllText(seedPath, seedText);

            var (exitCode, output) = RunPath(directory.FullName);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(File.ReadAllText(initPath)).IsEqualTo(initText);
            await Assert.That(output).Contains("the hash changed: run 'goodb migration lock'");

            const string expectedSeed = """
                module app
                insert Person p { p.id = 1 }
                insert Task t { t.id = 1; t.boss.id = 1 }
                alter entity Task { rename boss to lead }
                update Task t where t.lead.id == 1 set { t.lead.id = 2 }
                """;

            await Assert.That(File.ReadAllText(seedPath)).IsEqualTo(expectedSeed);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Notes_migration_data_statement_references_that_cannot_be_rewritten_automatically()
    {
        const string compositeInput = """
            create module app
            create entity Pair { tenant_id: Int; id: Int; rules { primary(tenant_id, id) } }
            create entity Entry { id: Int @primary; pair: Pair }
            insert Entry e { e.id = 1; e.pair = 1 }
            """;

        var (compositeExit, compositeConverted, compositeOutput) = Run(
            "0001_composite.goml",
            compositeInput
        );

        await Assert.That(compositeExit).IsEqualTo(1);
        await Assert.That(compositeConverted).IsEqualTo(compositeInput);
        await Assert.That(compositeOutput).Contains("e.pair");
        await Assert.That(compositeOutput).Contains("by hand");

        const string missingTargetInput = """
            create module app
            create entity Entry { id: Int @primary; owner: Ghost }
            insert Entry e { e.id = 1; e.owner = 1 }
            """;

        var (missingExit, missingConverted, missingOutput) = Run(
            "0001_missing.goml",
            missingTargetInput
        );

        await Assert.That(missingExit).IsEqualTo(1);
        await Assert.That(missingConverted).IsEqualTo(missingTargetInput);
        await Assert.That(missingOutput).Contains("e.owner");
        await Assert.That(missingOutput).Contains("by hand");
    }

    [Test]
    public async Task Rewrites_migration_data_statements_after_entity_or_module_rename_and_in_rhs_or_parentheses()
    {
        const string input = """
            create module old_app
            create entity old_app.Person { id: Int @primary }
            create entity old_app.Task { id: Int @primary; boss: old_app.Person?; note: String? }
            rename entity old_app.Person to Staff
            rename module old_app to new_app
            module new_app
            insert Staff s { s.id = 1 }
            insert Task t { t.id = 1; t.boss = 1 }
            update Task t where (t.boss) == 1 set { t.note = t.boss == 1 ? "yes" : "no" }
            delete Task t where 1 == (t.boss)
            """;

        const string expected = """
            create module old_app
            create entity old_app.Person { id: Int @primary }
            create entity old_app.Task { id: Int @primary; boss: old_app.Person?; note: String? }
            rename entity old_app.Person to Staff
            rename module old_app to new_app
            module new_app
            insert Staff s { s.id = 1 }
            insert Task t { t.id = 1; t.boss.id = 1 }
            update Task t where (t.boss.id) == 1 set { t.note = t.boss.id == 1 ? "yes" : "no" }
            delete Task t where 1 == (t.boss.id)
            """;

        var (exitCode, converted) = Convert("0001_renamed.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Prioritizes_primary_key_when_rewriting_old_shared_reference_in_later_migration()
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-primary-prio-");

        try
        {
            // Target declares unique(tenant_id, code) BEFORE unique(tenant_id, id), while id is @primary.
            const string initText = """
                create module app
                create entity app.Room {
                  id: Int @primary
                  tenant_id: Int
                  code: String

                  rules {
                    unique(tenant_id, code)
                    unique(tenant_id, id)
                  }
                }
                create entity app.Booking {
                  id: Int @primary
                  tenant_id: Int
                  room: Room(tenant_id: tenant_id)
                }
                """;

            const string seedText = """
                module app
                insert Booking b { b.id = 1; b.tenant_id = 1; b.room = 10 }
                """;

            var initPath = Path.Combine(directory.FullName, "0001_init.goml");
            var seedPath = Path.Combine(directory.FullName, "0002_seed.goml");
            File.WriteAllText(initPath, initText);
            File.WriteAllText(seedPath, seedText);

            // Convert ONLY 0002_seed.goml while 0001_init.goml still holds the old Room(tenant_id: tenant_id) form.
            var (exitCode, _) = RunPath(seedPath);

            await Assert.That(exitCode).IsEqualTo(0);

            await Assert.That(File.ReadAllText(seedPath)).Contains("b.room.id = 10");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Built_in_value_types_are_not_treated_as_references_in_migrations()
    {
        var valueTypes = Goodb.SourceGeneration.Emit.TypeMap.ValueTypes.Split(
            ", ",
            StringSplitOptions.RemoveEmptyEntries
        );

        var members = string.Join("\n", valueTypes.Select((type, i) => $"  v{i}: {type}?"));

        var assignments = string.Join("\n", valueTypes.Select((_, i) => $"  e.v{i} = 1"));

        var input =
            "create module app\n"
            + "create entity EveryType {\n"
            + "  id: Int @primary\n"
            + members
            + "\n}\n"
            + "insert EveryType e {\n"
            + "  e.id = 1\n"
            + assignments
            + "\n}\n";

        var (exitCode, converted) = Convert("0001_types.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(input);
    }

    [Test]
    public async Task Preserves_grouped_reference_comparisons_and_rewrites_rhs_of_dotted_map_and_compound_assignments()
    {
        const string input = """
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person?; backup: Person?; count: Int; marks: Map<String, String> }
            delete Task t where (t.boss == t.backup) != false
            delete Task t where true == (t.boss is null)
            delete Task t where t.boss == (t.backup)
            delete Task t where t.boss == (t.backup is null ? 1 : 2)
            delete Task t where t.boss == (t.backup == 1 ? 10 : 20)
            delete Task t where t.boss > t.backup
            update Task t set {
              t.boss.id = t.backup == 1 ? 10 : 20
              t.marks["k"] = t.boss == 1 ? "a" : "b"
              t.count += t.boss == 1 ? 1 : 0
            }
            keep entity Task
            restore entity Task
            insert Task t { t.id = 9; t.boss = 1; t.count = 0 }
            """;

        const string expected = """
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person?; backup: Person?; count: Int; marks: Map<String, String> }
            delete Task t where (t.boss == t.backup) != false
            delete Task t where true == (t.boss is null)
            delete Task t where t.boss == (t.backup)
            delete Task t where t.boss.id == (t.backup is null ? 1 : 2)
            delete Task t where t.boss.id == (t.backup.id == 1 ? 10 : 20)
            delete Task t where t.boss.id > t.backup.id
            update Task t set {
              t.boss.id = t.backup.id == 1 ? 10 : 20
              t.marks["k"] = t.boss.id == 1 ? "a" : "b"
              t.count += t.boss.id == 1 ? 1 : 0
            }
            keep entity Task
            restore entity Task
            insert Task t { t.id = 9; t.boss.id = 1; t.count = 0 }
            """;

        var (exitCode, converted) = Convert("0001_grouped.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Notes_ambiguous_old_shared_reference_with_multiple_matching_uniques()
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-ambig-uniq-");

        try
        {
            const string initText = """
                create module app
                create entity app.Room {
                  id: Int @primary
                  tenant_id: Int
                  code: String
                  slug: String

                  rules {
                    unique(tenant_id, code)
                    unique(tenant_id, slug)
                  }
                }
                create entity app.Booking {
                  id: Int @primary
                  tenant_id: Int
                  room: Room(tenant_id: tenant_id)
                }
                """;

            const string seedText = """
                module app
                insert Booking b { b.id = 1; b.tenant_id = 1; b.room = "a" }
                """;

            var initPath = Path.Combine(directory.FullName, "0001_init.goml");
            var seedPath = Path.Combine(directory.FullName, "0002_seed.goml");
            File.WriteAllText(initPath, initText);
            File.WriteAllText(seedPath, seedText);

            var (exitCode, output) = RunPath(seedPath);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(File.ReadAllText(seedPath)).IsEqualTo(seedText);
            await Assert.That(output).Contains("b.room");
            await Assert.That(output).Contains("by hand");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Test]
    public async Task Preserves_ternary_reference_equality_bare_delete_boundaries_and_chained_references()
    {
        const string input = """
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person?; backup: Person?; parent: Task?; note: String? }
            update Task t set {
              t.note = t.boss == t.backup ? "same" : "diff"
              t.note = t.boss == null ? "none" : "some"
              t.boss = t.parent.boss
              t.boss = t.parent.boss.id
            }
            delete Task t where t.boss == t.parent.boss
            delete Task t where t.parent.boss == t.boss
            delete Task t where t.boss == (t.parent.boss)
            delete Task t where t.parent.boss == 1
            delete Task t where 1 == t.parent.boss
            delete Task t where t.parent.boss in [1, 2]
            delete Task t where t.boss < t.parent.boss
            delete Task t where t.boss == t.parent.boss.id
            delete Task t where t.boss == null ?? 1
            delete Task t
            insert Task t { t.id = 1; t.boss = 1 }
            delete Task t
            alter entity Task { add lead: Person? }
            insert Task t { t.id = 2; t.lead = 3 }
            """;

        const string expected = """
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person?; backup: Person?; parent: Task?; note: String? }
            update Task t set {
              t.note = t.boss == t.backup ? "same" : "diff"
              t.note = t.boss == null ? "none" : "some"
              t.boss = t.parent.boss
              t.boss.id = t.parent.boss.id
            }
            delete Task t where t.boss == t.parent.boss
            delete Task t where t.parent.boss == t.boss
            delete Task t where t.boss == (t.parent.boss)
            delete Task t where t.parent.boss.id == 1
            delete Task t where 1 == t.parent.boss.id
            delete Task t where t.parent.boss.id in [1, 2]
            delete Task t where t.boss.id < t.parent.boss.id
            delete Task t where t.boss.id == t.parent.boss.id
            delete Task t where t.boss.id == null ?? 1
            delete Task t
            insert Task t { t.id = 1; t.boss.id = 1 }
            delete Task t
            alter entity Task { add lead: Person? }
            insert Task t { t.id = 2; t.lead.id = 3 }
            """;

        var (exitCode, converted) = Convert("0001_edge_cases.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Rewrites_else_update_same_else_insert_and_coalescing_comparisons()
    {
        const string input = """
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person?; backup: Person?; note: String? }
            insert Task t matched by t.id { t.id = 1; t.boss = 1 } else update same if t.boss == 1 { t.boss = 2 }
            insert Task t matched by t.id { t.id = 2; t.boss = 1 } else update same except t.note { t.boss = 3 }
            insert Task t matched by t.id { t.id = 3; t.boss = 1 } else update same if t.boss == 1
            insert Task t { t.id = 4; t.boss = 4 }
            insert Task t matched by t.id { t.id = 5; t.boss = 1 } else update same
            insert Task t { t.id = 6; t.boss = 6 }
            update Task t matched by t.id == 1 { t.boss = 2 } else insert { t.id = 1; t.boss = 1 }
            update Task t matched by t.id == 2 { t.boss = 2 } else insert same except t.note { t.boss = 3 }
            delete Task t where t.boss == t.backup ?? 1
            delete Task t where 1 ?? t.backup == t.boss
            """;

        const string expected = """
            create module app
            create entity Person { id: Int @primary }
            create entity Task { id: Int @primary; boss: Person?; backup: Person?; note: String? }
            insert Task t matched by t.id { t.id = 1; t.boss.id = 1 } else update same if t.boss.id == 1 { t.boss.id = 2 }
            insert Task t matched by t.id { t.id = 2; t.boss.id = 1 } else update same except t.note { t.boss.id = 3 }
            insert Task t matched by t.id { t.id = 3; t.boss.id = 1 } else update same if t.boss.id == 1
            insert Task t { t.id = 4; t.boss.id = 4 }
            insert Task t matched by t.id { t.id = 5; t.boss.id = 1 } else update same
            insert Task t { t.id = 6; t.boss.id = 6 }
            update Task t matched by t.id == 1 { t.boss.id = 2 } else insert { t.id = 1; t.boss.id = 1 }
            update Task t matched by t.id == 2 { t.boss.id = 2 } else insert same except t.note { t.boss.id = 3 }
            delete Task t where t.boss.id == t.backup.id ?? 1
            delete Task t where 1 ?? t.backup.id == t.boss.id
            """;

        var (exitCode, converted) = Convert("0001_upsert_and_coalesce.goml", input);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Notes_reference_literal_in_update_matched_by_and_still_rewrites_else_insert()
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-update-matched-by-");

        try
        {
            const string text = """
                create module app
                create entity Person { id: Int @primary }
                create entity Task { id: Int @primary; boss: Person @unique; note: String? }
                update Task t matched by t.boss == 1 { t.note = "x" } else insert { t.id = 1; t.boss = 1 }
                """;

            var path = Path.Combine(directory.FullName, "0001_init.goml");
            File.WriteAllText(path, text);

            var (exitCode, output) = RunPath(path);
            var after = File.ReadAllText(path);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(after).Contains("matched by t.boss == 1");
            await Assert.That(after).Contains("else insert { t.id = 1; t.boss.id = 1 }");
            await Assert.That(output).Contains("'t.boss' in 'update … matched by'");
            await Assert.That(output).Contains("as 't.boss.<part> == …'");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string SqlBlockCases([CallerFilePath] string here = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(here)!,
                "../Goodb.Language.Tests/Migrations/sql-block-cases.json"
            )
        );
}
