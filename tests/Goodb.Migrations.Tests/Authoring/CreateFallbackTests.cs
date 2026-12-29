using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a condition of the schema with <c>??</c> (078).</summary>
public class CreateFallbackTests
{
    private const string Session = "session reader: String;";

    private const string Members =
        "entity Item { id: Int @primary; v: Int?; w: Int?; o: String?; }";

    private static string WithRule(string rule) =>
        $"entity Item {{ id: Int @primary; v: Int?; w: Int?; o: String?; rules {{ {rule}; }} }}";

    [Test]
    [Arguments(
        "check((v ?? 0) <= 5)",
        "entity Item { id: Int @primary; v: Int? @check((v ?? 0) <= 5); w: Int?; o: String?; }",
        "alter v: Int? @check((v ?? 0) <= 5);"
    )]
    [Arguments("check((v ?? w ?? 0) <= 5)", null, "add check((v ?? w ?? 0) <= 5);")]
    [Arguments("unique(o, where: (v ?? 3) > 1)", null, "add unique(o, where: (v ?? 3) > 1);")]
    [Arguments("index(o, where: (v ?? 3) > 1)", null, "add index(o, where: (v ?? 3) > 1);")]
    [Arguments(
        "postgres::policy((o ?? \"nobody\") == session::reader)",
        null,
        "add postgres::policy((o ?? \"nobody\") == session::reader);"
    )]
    public async Task A_condition_with_a_fallback_is_written_as_the_schema_has_it(
        string condition,
        string? entity,
        string expected
    )
    {
        var text = Created(
            [$"create module m; create {Session} create {Members}"],
            $"module m; {Session} {entity ?? WithRule(condition)}"
        );

        await Assert.That(text).Contains(expected);
    }

    [Test]
    [Arguments(
        "entity Item { id: Int @primary; v: Int? @check((v ?? 0) <= 5); w: Int?; o: String?; }"
    )]
    [Arguments(
        "entity Item { id: Int @primary; v: Int?; w: Int?; o: String?; rules { unique(o, where: (v ?? 3) > 1); } }"
    )]
    public async Task A_condition_with_a_fallback_that_the_migrations_have_is_no_change(
        string entity
    )
    {
        var rounds = new CreateRounds();
        var schema = Project($"module m; {entity}");

        await Assert.That(rounds.Create(schema)).IsNull();
        await Assert.That(rounds.Create(schema)).IsNull();
        await Assert.That(rounds.Migrations.Count).IsEqualTo(1);
    }
}
