using System.Threading.Tasks;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

// Feature 041: the SQL of a 'declare' is trusted for everything but what keeps rows apart.
public sealed class DeclaredGuardTests
{
    private const string Created = """
        create module app;
        create session tenant_id: Uuid;
        create
        entity Note { id: Int @primary; tenant_id: Uuid; owner: Uuid? @default(session::tenant_id); author: Uuid?; rules { postgres::policy(tenant_id == session::tenant_id); } }
        """;

    private const string Condition = "tenant_id == session::tenant_id";

    [Test]
    [Arguments(
        $"remove postgres::policy({Condition}); add policy({Condition});",
        "from one database to all"
    )]
    [Arguments(
        $"remove postgres::policy({Condition}); add postgres::policy({Condition}, name: \"other\");",
        "another name"
    )]
    [Arguments(
        "alter owner: Uuid?; alter author: Uuid? @default(session::tenant_id);",
        "a default"
    )]
    public async Task A_declare_that_changes_what_keeps_rows_apart_is_refused(
        string changes,
        string what
    )
    {
        var declared = $"alter entity Note {{ {changes} }}";

        foreach (var database in Databases())
        {
            await Assert
                .That(ProblemOf(declared, database))
                .Contains("'declare' writes no policy")
                .Because(what);
        }
    }

    [Test]
    public async Task A_declare_that_leaves_policies_and_session_defaults_alone_is_taken()
    {
        foreach (var database in Databases())
        {
            await Assert
                .That(ProblemOf("alter entity Note { add level: Int?; }", database))
                .IsNull();
        }
    }

    // Feature 048: the policy of the table of a collection reads the key of its owner, which the policy of the owner
    // may not.
    [Test]
    [Arguments("alter id: Long @primary;", "another type")]
    [Arguments(
        "rename id to legacy_id; alter legacy_id: Int; add id: Int @primary;",
        "another column of the same name"
    )]
    public async Task A_declare_that_changes_the_key_that_the_items_of_an_owner_are_held_by_is_refused(
        string changes,
        string what
    )
    {
        const string Tagged = """
            create module app;
            create session tenant_id: Uuid;
            create
            entity Note { id: Int @primary; tenant_id: Uuid; tags: Set<String>(table: "note_tags"); rules { postgres::policy(tenant_id == session::tenant_id); } }
            """;

        await Assert
            .That(
                ProblemOf(
                    $"alter entity Note {{ {changes} }}",
                    PostgreSqlTranslation.Instance,
                    Tagged
                )
            )
            .Contains("'declare' writes no policy")
            .Because(what);
    }

    private static IDatabaseTranslation[] Databases() =>
        [PostgreSqlTranslation.Instance, SqliteTranslation.Instance];

    private static string? ProblemOf(
        string declared,
        IDatabaseTranslation database,
        string created = Created
    )
    {
        var migrations = new[]
        {
            Parsed(1, created),
            Parsed(2, $"module app;\ndeclare {{ {declared} }} run {{ sql {{ SELECT 1 }} }}\n"),
        };

        var replay = MigrationReplay.Run(migrations, NamingConvention.SnakeCase);

        var translated = MigrationTranslation.Of(
            migrations,
            replay,
            NamingConvention.SnakeCase,
            database
        );

        return translated[^1].Problem;
    }

    private static MigrationFile Parsed(int number, string text) =>
        MigrationParser.Parse($"migrations/{number:D4}_m{number}.goml", text);
}
