using System.Linq;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Feature 101: a member of an index is the call of a declared function over members and literals.</summary>
public sealed class IndexCallTests
{
    private const string Functions = """
        module app

        session tenant: Uuid

        function lower(value: String): String = "lower"
        function fold(value: String?): String? = postgres::"public.fold", sqlite::"fold"
        function part(value: String, size: Int): String = "part"
        function big(value: Long): Long = "big"
        function amount(value: String): Decimal = "amount"
        function document(value: String): JsonText = "document"
        function now_here(): String = "now_here"
        function server_only(value: String): String = postgres::"server_only"

        entity Shop { id: Int @primary }
        """;

    private const string Members =
        "id: Int @primary; email: String; name: String; nick: String?; day: Int; shop: Shop; tags: List<String>;";

    [Test]
    [Arguments(
        "unique(lower(email));",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"t_lower_email_key\" ON \"app\".\"t\" (\"lower\"(CAST(\"email\" AS text)))"
    )]
    [Arguments(
        "index(lower(name) desc, day);",
        "CREATE INDEX IF NOT EXISTS \"t_lower_name_day_idx\" ON \"app\".\"t\" (\"lower\"(CAST(\"name\" AS text)) DESC, \"day\")"
    )]
    [Arguments(
        "unique(lower(email), where: day > 0, name: \"one\");",
        "CREATE UNIQUE INDEX IF NOT EXISTS \"one\" ON \"app\".\"t\" (\"lower\"(CAST(\"email\" AS text))) WHERE"
    )]
    [Arguments("index(part(email, 3));", "(\"part\"(CAST(\"email\" AS text), CAST(3 AS integer))")]
    [Arguments("index(fold(nick));", "(\"public\".\"fold\"(CAST(\"nick\" AS text)))")]
    [Arguments("index(app.lower(email));", "(\"lower\"(CAST(\"email\" AS text)))")]
    [Arguments(
        "postgres::index(server_only(email));",
        "(\"server_only\"(CAST(\"email\" AS text)))"
    )]
    public async Task The_index_is_over_the_call(string rule, string expected)
    {
        await Assert.That(Reported(rule)).IsEmpty();

        await Assert
            .That(Filled.Generated(Schema(rule), "").Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains(expected);
    }

    [Test]
    [Arguments("index(nothing(email));", "ORM508")]
    [Arguments("index(lower(day));", "ORM508")]
    [Arguments("index(lower(email, name));", "ORM508")]
    [Arguments("index(lower(nick));", "ORM508")]
    [Arguments("index(lower(shop));", "ORM508")]
    [Arguments("index(lower(tags));", "ORM508")]
    [Arguments("index(lower(\"x\"));", "ORM508")]
    [Arguments("index(now_here());", "ORM508")]
    [Arguments("index(part(email, \"x\"));", "ORM508")]
    [Arguments("index(server_only(email));", "ORM508")]
    [Arguments("index(document(email));", "ORM508")]
    [Arguments("unique(amount(email));", "ORM508")]
    [Arguments("index(lower(missing));", "ORM031")]
    [Arguments("index(lower(lower(email)));", "ORM692")]
    [Arguments("index(lower(email + name));", "ORM692")]
    [Arguments("index(lower(session::tenant));", "ORM692")]
    [Arguments("index(lower(shop.id));", "ORM692")]
    [Arguments("index(part(email, 1)); index(part(email, 2));", "ORM032")]
    public async Task What_no_index_may_call_is_refused(string rule, string expected)
    {
        await Assert
            .That(string.Join("|", Reported(rule).Select(x => x[..6]).Distinct()))
            .IsEqualTo(expected);
    }

    // It is an index and no constraint, as one with 'where:' is.
    [Test]
    public async Task A_conflict_does_not_name_it()
    {
        var reported = Filled.Diagnostics(
            Schema("unique(lower(email));"),
            "mutation add(e: String, s: Shop, tags: List<String>) { insert T t matched by t.email { t.id = 1; t.email = e; t.name = e; "
                + "t.day = 1; t.shop = s; t.tags = tags } else discard }"
        );

        await Assert
            .That(string.Join("\n", reported))
            .Contains("'matched by email' is not a key of 'T'");
    }

    [Test]
    public async Task A_function_of_another_module_is_called_with_its_name()
    {
        (string Path, string Text)[] files =
        [
            ("schema/a.goql", "module a\nfunction lower(value: String): String = \"lower\""),
            (
                "schema/b.goql",
                "module b\nentity T { id: Int @primary; email: String; rules { index(a.lower(email)) } }"
            ),
        ];

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();

        await Assert
            .That(Filled.GeneratedOfSchemas(files).Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains("\"t_lower_email_idx\" ON \"b\".\"t\" (\"lower\"(CAST(\"email\" AS text)))");
    }

    // As a default does (072), it calls the function of the module where it is written.
    [Test]
    public async Task An_index_of_a_trait_calls_the_function_of_the_module_of_the_trait()
    {
        (string Path, string Text)[] files =
        [
            (
                "schema/a.goql",
                "module a\nfunction fold(value: String): String = \"lower\"\n"
                    + "trait Named { name: String; rules { index(fold(name)) } }"
            ),
            (
                "schema/b.goql",
                "module b\nfunction fold(value: Int): Int = \"abs\"\n"
                    + "entity T extending a.Named { id: Int @primary }"
            ),
        ];

        await Assert.That(Filled.DiagnosticsOfSchemas(files)).IsEmpty();

        await Assert
            .That(Filled.GeneratedOfSchemas(files).Replace("\\\"", "\"").Replace("\"\"", "\""))
            .Contains("\"t_fold_name_idx\" ON \"b\".\"t\" (\"lower\"(CAST(\"name\" AS text)))");
    }

    private static string[] Reported(string rule) => Filled.Diagnostics(Schema(rule));

    private static string Schema(string rule) =>
        $"{Functions}\nentity T {{ {Members} rules {{ {rule} }} }}";
}
