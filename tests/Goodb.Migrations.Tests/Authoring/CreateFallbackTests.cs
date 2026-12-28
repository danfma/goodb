using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of a condition of the schema with <c>??</c> (078).</summary>
public class CreateFallbackTests
{
    private const string Session = "session reader: String;";

    private const string Members =
        "entity Item { id: Int @primary; v: Int?; w: Int?; o: String?; }";

    [Test]
    [Arguments("@check((v ?? 0) <= 5)")]
    [Arguments("@check((v ?? w ?? 0) <= 5)")]
    [Arguments("@unique(o, where: (v ?? 3) > 1)")]
    [Arguments("@index(o, where: (v ?? 3) > 1)")]
    [Arguments("@postgres::policy((o ?? \"nobody\") == session::reader)")]
    public async Task A_condition_with_a_fallback_is_written_as_the_schema_has_it(string condition)
    {
        var text = Created(
            [$"create module m; create {Session} create {Members}"],
            $"module m; {Session} {condition} {Members}"
        );

        await Assert.That(text).Contains($"add {condition};");
    }

    [Test]
    [Arguments("@check((v ?? 0) <= 5)")]
    [Arguments("@unique(o, where: (v ?? 3) > 1)")]
    public async Task A_condition_with_a_fallback_that_the_migrations_have_is_no_change(
        string condition
    )
    {
        var rounds = new CreateRounds();
        var schema = Project($"module m; {condition} {Members}");

        await Assert.That(rounds.Create(schema)).IsNull();
        await Assert.That(rounds.Create(schema)).IsNull();
        await Assert.That(rounds.Migrations.Count).IsEqualTo(1);
    }
}
