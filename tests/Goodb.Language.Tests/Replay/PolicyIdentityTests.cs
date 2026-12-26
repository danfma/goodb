using System.Linq;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Annotations;

namespace Goodb.Language.Tests.Replay;

/// <summary>What tells one policy from another, and what a policy of the migration language may not say (041).</summary>
public class PolicyIdentityTests
{
    private const string Tenant = "tenant_id == session::tenant_id";

    private const string Head = """
        create module app;
        create session tenant_id: Uuid;

        """;

    private const string Members = "entity Note { id: Int @primary; tenant_id: Uuid; }";

    private static string Created(string policies) => $"{Head}create {policies} {Members}";

    private static string Change(string change) => $"module app;\nalter entity Note {{ {change} }}";

    private static string[] Left(string created, string change) =>
        [
            .. Replayed
                .State(created, Change(change))
                .Modules.Single()
                .Entities.Single()
                .Policies.Select(x => $"{x.Database?.Value ?? "every"} {x.SqlName ?? "-"}"),
        ];

    [Test]
    public async Task The_catalogue_says_which_databases_an_annotation_takes()
    {
        await Assert
            .That(AnnotationCatalog.Find(AnnotationCatalog.Policy)!.Databases)
            .IsEquivalentTo([DatabaseName.PostgreSql]);

        await Assert.That(AnnotationCatalog.Find("unique")!.Databases).IsEmpty();
    }

    [Test]
    [Arguments($"@postgres::policy({Tenant}) @policy({Tenant})", "@postgres::policy", "every -")]
    [Arguments($"@policy({Tenant}) @postgres::policy({Tenant})", "@postgres::policy", "every -")]
    [Arguments($"@policy({Tenant}) @postgres::policy({Tenant})", "@policy", "postgres -")]
    [Arguments(
        $"@postgres::policy({Tenant}) @postgres::policy({Tenant})",
        "@postgres::policy",
        "postgres -"
    )]
    public async Task A_removal_takes_one_policy_of_its_database(
        string created,
        string removed,
        string left
    )
    {
        await Assert
            .That(Left(Created(created), $"remove {removed}({Tenant});"))
            .IsEquivalentTo([left]);
    }

    [Test]
    [Arguments($"remove @postgres::policy({Tenant});")]
    [Arguments($"remove @postgres::policy({Tenant}, name: \"other\");")]
    [Arguments($"remove @policy({Tenant}, name: \"kept\");")]
    public async Task A_removal_that_does_not_name_the_policy_as_it_is_declared_is_refused(
        string change
    )
    {
        var said = Replayed.Said(
            Created($"@postgres::policy({Tenant}, name: \"kept\")"),
            Change(change)
        );

        await Assert.That(said).Contains("ORM236");
    }

    [Test]
    public async Task A_named_policy_is_removed_by_its_name_and_database()
    {
        var left = Left(
            Created($"@postgres::policy({Tenant}, name: \"kept\") @policy({Tenant})"),
            $"remove @postgres::policy({Tenant}, name: \"kept\");"
        );

        await Assert.That(left).IsEquivalentTo(["every -"]);
    }

    [Test]
    [Arguments(
        $"create @sqlite::policy({Tenant}) entity Other {{ id: Int @primary; tenant_id: Uuid; }}"
    )]
    [Arguments($"alter entity Note {{ add @sqlite::policy({Tenant}); }}")]
    [Arguments($"alter entity Note {{ remove @sqlite::policy({Tenant}); }}")]
    public async Task A_policy_of_SQLite_is_refused(string change)
    {
        var said = Replayed.Said(Created($"@policy({Tenant})"), "module app;\n" + change);

        await Assert.That(said).Contains("ORM358");
    }

    [Test]
    [Arguments(
        "create @policy(tenant_id == owner_of(id) || tenant_id == session::tenant_id) entity Other { id: Int @primary; tenant_id: Uuid; }"
    )]
    [Arguments(
        "alter entity Note { add @policy(tenant_id == app::owner_of(id) && tenant_id == session::tenant_id); }"
    )]
    [Arguments(
        "declare { alter entity Note { add @policy(owner_of(id) == session::tenant_id); } } run { postgres::sql { SELECT 1 } }"
    )]
    public async Task A_call_of_a_function_in_a_policy_is_refused(string change)
    {
        var said = Replayed.Said(Created($"@policy({Tenant})"), "module app;\n" + change);

        await Assert.That(said).Contains("ORM374");
    }
}
