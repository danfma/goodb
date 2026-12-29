using System;
using System.Linq;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Translation;

/// <summary>
/// 041: a policy makes way only for a change of a column that it reads and that PostgreSQL refuses under it, or for
/// a change of the policy itself.
/// </summary>
public sealed class PolicySuspensionTests
{
    private const string Created = """
        create module app;
        create session tenant_id: Uuid;
        create function make_id(): Uuid = "public.make_id";
        create
        entity Note {
          id: Uuid @primary @default(make_id());
          tenant_id: Uuid;
          rank: Byte;
          title: String?;
          body: String @default("none");

          rules {
            postgres::policy(tenant_id == session::tenant_id);
          }
        }
        """;

    [Test]
    public async Task A_default_that_names_its_function_in_another_module_runs_nothing()
    {
        var statements = StatementsOfTheLast(
            Created,
            "create module shared;\ncreate function make_id(): Uuid = \"public.make_id\";\n"
                + "module app;\nalter entity Note { alter id: Uuid @primary @default(shared.make_id()); }"
        );

        await Assert.That(statements).DoesNotContain("ALTER TABLE");
        await Assert.That(statements).DoesNotContain("POLICY");
    }

    [Test]
    [Arguments("alter body: String @default(\"other\");")]
    [Arguments("alter body: String;")]
    [Arguments("alter body: String? @default(\"none\");")]
    [Arguments("alter title: String @default(\"\");")]
    [Arguments("alter rank: Short;")]
    [Arguments("alter rank: Long;")]
    [Arguments("rename title to heading;")]
    [Arguments("add extra: Int?;")]
    [Arguments("drop title;")]
    public async Task A_change_of_a_column_that_no_policy_reads_leaves_the_policy(string change)
    {
        var statements = StatementsOfTheLast(
            Created,
            $"module app;\nalter entity Note {{ {change} }}"
        );

        await Assert.That(statements).DoesNotContain("POLICY");
        await Assert.That(statements).DoesNotContain("ROW LEVEL SECURITY");
    }

    [Test]
    public async Task A_rename_of_a_column_that_a_policy_reads_rewrites_its_comment_alone()
    {
        var statements = StatementsOfTheLast(
            Created,
            "module app;\nalter entity Note { rename tenant_id to owner_id; }"
        );

        await Assert.That(statements).DoesNotContain("DROP POLICY");
        await Assert.That(statements).Contains("ELSIF EXISTS (SELECT 1 FROM pg_policy");
        await Assert
            .That(statements)
            .Contains(
                "COMMENT ON POLICY \"note_policy\" ON \"app\".\"note\" IS 'goodb: \"owner_id\" = "
            );
    }

    [Test]
    public async Task A_change_of_the_type_of_a_column_that_a_policy_reads_drops_and_makes_it()
    {
        var statements = StatementsOfTheLast(
            "create module app;\ncreate session level: Int;\n"
                + "create entity Note { id: Int @primary; rank: Int; rules { postgres::policy(rank <= session::level); } }",
            "module app;\nalter entity Note { alter rank: Long; }"
        );

        await Assert.That(statements).Contains("DROP POLICY IF EXISTS \"note_policy\"");
        await Assert.That(statements).Contains("CREATE POLICY \"note_policy\"");
        await Assert.That(statements).DoesNotContain("DISABLE ROW LEVEL SECURITY");
    }

    [Test]
    public async Task A_policy_that_is_added_leaves_the_others()
    {
        var statements = StatementsOfTheLast(
            Created,
            "module app;\nalter entity Note { add postgres::policy(true, to: \"dispatcher\"); }"
        );

        await Assert.That(statements).DoesNotContain("DROP POLICY");
        await Assert.That(statements).Contains("CREATE POLICY \"note_dispatcher_policy\"");

        // The one that stays is made only where the database lacks it, ahead of row security holding the table.
        await Assert.That(statements).Contains("IF NOT EXISTS (SELECT 1 FROM pg_policy");
    }

    [Test]
    public async Task A_dropped_member_that_a_policy_read_takes_the_policy_first()
    {
        var statements = StatementsOfTheLast(
            Created,
            "module app;\nalter entity Note { remove postgres::policy(tenant_id == session::tenant_id); "
                + "drop tenant_id; add tenant_id: Uuid?; add postgres::policy(tenant_id == session::tenant_id); }"
        );

        await Assert.That(statements).StartsWith("DROP POLICY IF EXISTS \"note_policy\"");
        await Assert.That(statements).Contains("CREATE POLICY \"note_policy\"");
    }

    private static string StatementsOfTheLast(params string[] texts)
    {
        var lines = texts.Select((x, i) => $"m{i + 1} {MigrationHash.Of(x).Value} 1\n");

        var files = texts
            .Select((x, i) => new MigrationDirectoryFile($"migrations/{i + 1:D4}_m{i + 1}.goml", x))
            .Append(
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    "goodb-migrations 1 naming=snake_case\n" + string.Concat(lines)
                )
            )
            .ToList();

        var reading = ReadableDirectory.From(files);

        var directory = reading.Directory is { } readable
            ? PreparedDirectory.Of(readable, PostgreSqlMigrationDatabase.Instance)
            : throw new InvalidOperationException(
                string.Join('\n', reading.Diagnostics.Select(x => x.Message))
            );

        var replay = directory.InFileOrder;

        return replay.Migrations.Count == texts.Length && replay.Migrations[^1].Unwritable is null
            ? string.Join('\n', replay.Migrations[^1].Statements.Select(x => x.Sql))
            : throw new InvalidOperationException(
                string.Join(
                    '\n',
                    replay
                        .Replay.Diagnostics.Select(x => x.Message)
                        .Concat(replay.Migrations.Select(x => x.Unwritable?.Message))
                )
            );
    }
}
