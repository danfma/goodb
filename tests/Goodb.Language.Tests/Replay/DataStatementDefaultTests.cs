using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Command;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using NamingConvention = Goodb.SourceGeneration.Emit.NamingConvention;

namespace Goodb.Language.Tests.Replay;

// 031, "Data statements": an 'insert' calls the function of a '@default' that it leaves out, as a mutation does.
public sealed class DataStatementDefaultTests
{
    private const string Plans = """
        create module app;
        create function new_id(): Uuid = postgres::"pg_catalog.uuidv7", sqlite::"new_uuid";
        create entity Plan { id: Uuid @primary @default(new_id()); name: String; }
        """;

    private const string Insert = """
        module app;
        insert Plan p { p.name = "free" }
        """;

    [Test]
    public async Task A_default_that_is_left_out_is_called()
    {
        var result = Replayed.Run(Plans, Insert);

        await Assert.That(Replayed.Said(result)).IsEqualTo(string.Empty);

        await Assert
            .That(Rendered(result).Single())
            .IsEqualTo(
                "INSERT INTO \"app\".\"plan\" (\"name\", \"id\") VALUES ($1, \"pg_catalog\".\"uuidv7\"())"
            );
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_statement_is_that_of_the_same_mutation(string database)
    {
        var renderer =
            database == "postgres"
                ? (SqlDialectRendererBase)PostgreSqlRenderer.Instance
                : SqliteRenderer.Instance;

        var data = Replayed.Run(Plans, Insert).Steps.OfType<DataStep>().Single();

        var mutation = MutationOf(
            """
            module app;
            function new_id(): Uuid = postgres::"pg_catalog.uuidv7", sqlite::"new_uuid";
            entity Plan { id: Uuid @primary @default(new_id()); name: String; }
            mutation add(name: String) { insert Plan p { p.name = name } }
            """
        );

        await Assert.That(Written(renderer, data.Plan)).IsEqualTo(Written(renderer, mutation));
    }

    [Test]
    public async Task Each_line_calls_the_function_as_it_is_declared_there()
    {
        var result = Replayed.Run(
            Plans,
            """
            module app;
            insert Plan p { p.name = "before" }
            alter function new_id(): Uuid = postgres::"pg_catalog.gen_random_uuid";
            insert Plan p { p.name = "after" }
            """
        );

        await Assert.That(Replayed.Said(result)).IsEqualTo(string.Empty);
        await Assert.That(Rendered(result)[0]).Contains("\"uuidv7\"()");
        await Assert.That(Rendered(result)[1]).Contains("\"gen_random_uuid\"()");
    }

    [Test]
    public async Task A_function_that_comes_later_is_not_declared_at_that_line()
    {
        var said = Replayed.Said(
            """
            create module app;
            create entity Plan { id: Uuid @primary @default(new_id()); name: String; }
            insert Plan p { p.name = "free" }
            create function new_id(): Uuid = postgres::"pg_catalog.uuidv7";
            """
        );

        // Said of the entity, which 066 holds to what is declared at the statement.
        await Assert.That(said).StartsWith("ORM236 0001(2,");
        await Assert.That(said).Contains("'new_id' is not declared as a function of module 'app'");
    }

    [Test]
    public async Task A_function_of_another_module_stays_while_its_file_replays()
    {
        var result = Replayed.Run(
            """
            create module platform;
            create function new_id(): Uuid = postgres::"pg_catalog.uuidv7";
            create module app;
            create entity Plan { id: Uuid @primary @default(platform.new_id()); name: String; }
            """,
            """
            module app;
            insert Plan p { p.name = "free" }
            """,
            "module app; keep entity Plan; keep module app; keep module platform;",
            "restore module platform; restore module app; module app; restore entity Plan;",
            """
            rename module platform to core;
            module app;
            insert Plan p { p.name = "moved" }
            alter entity Plan { alter id: Uuid; }
            module core;
            drop function new_id;
            """
        );

        await Assert.That(Replayed.Said(result)).IsEqualTo(string.Empty);
        await Assert.That(Rendered(result).Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_default_that_names_another_module_calls_its_function()
    {
        var result = Replayed.Run(
            """
            create module platform;
            create function new_id(): Uuid = postgres::"pg_catalog.uuidv7";
            create module app;
            create entity Plan { id: Uuid @primary @default(platform.new_id()); name: String; }
            insert Plan p { p.name = "free" }
            """
        );

        await Assert.That(Replayed.Said(result)).IsEqualTo(string.Empty);
        await Assert.That(Rendered(result).Single()).Contains("\"uuidv7\"()");
    }

    [Test]
    [Arguments("insert Plan p { p.id = new_id() p.name = \"a\" }")]
    [Arguments("update Plan p where p.id == new_id() set { p.name = \"a\" }")]
    [Arguments("delete Plan p where p.id == new_id();")]
    public async Task A_call_that_a_person_writes_stays_refused(string statement)
    {
        var said = Replayed.Said(Plans, "module app;\n" + statement);

        await Assert.That(said).Contains("ORM239 0002(2,");
        await Assert.That(said).Contains("new_id");
        await Assert.That(said).Contains("is not declared");
    }

    [Test]
    public async Task A_session_value_that_is_left_out_is_to_be_assigned()
    {
        var said = Replayed.Said(
            """
            create module app;
            create session who: Uuid;
            create entity Note { id: Int @primary; owner: Uuid @default(session::who); }
            insert Note n { n.id = 1 }
            """
        );

        await Assert.That(said).StartsWith("ORM239 0001(4,");
        await Assert.That(said).Contains("'owner'");
        await Assert.That(said).Contains("assign 'owner'");
    }

    [Test]
    public async Task A_session_value_that_is_assigned_is_taken()
    {
        var said = Replayed.Said(
            """
            create module app;
            create session who: Uuid;
            create entity Note { id: Int @primary; owner: Uuid @default(session::who); }
            insert Note n { n.id = 1 n.owner = "00000000-0000-0000-0000-000000000001" }
            """
        );

        await Assert.That(said).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_conflict_over_a_key_that_a_function_gives_is_that_of_a_mutation()
    {
        var said = Replayed.Said(
            Plans,
            """
            module app;
            insert Plan p matched by p.id { p.name = "free" } else discard;
            """
        );

        await Assert.That(said).Contains("0002(2,");
        await Assert.That(said).Contains("new_id");
    }

    [Test]
    public async Task A_member_that_is_assigned_is_not_called()
    {
        var result = Replayed.Run(
            Plans,
            """
            module app;
            insert Plan p { p.id = "00000000-0000-0000-0000-000000000001" p.name = "free" }
            """
        );

        await Assert.That(Replayed.Said(result)).IsEqualTo(string.Empty);
        await Assert.That(Rendered(result).Single()).DoesNotContain("uuidv7");
    }

    private static List<string> Rendered(ReplayResult result) =>
        [
            .. result
                .Steps.OfType<DataStep>()
                .Select(x => Written(PostgreSqlRenderer.Instance, x.Plan)),
        ];

    // Without what the mutation would give back, which a data statement does not ask for.
    private static string Written(SqlDialectRendererBase renderer, PlannedCommand planned) =>
        renderer.Render((InsertStatement)planned.Statement with { Returning = null });

    private static PlannedCommand MutationOf(string schema)
    {
        var settings = new ProjectSettings("", "", NamingConvention.SnakeCase, default);

        var file = ProjectCheck.Run([new ProjectFile("schema/app.goql", schema)], settings).Files[
            0
        ];

        var entities = new ProjectEntities([file.Schema], settings);

        return MutationJudge
            .Judge(CommandFile.Of(file.Path, file.Units), entities)
            .Mutations.Single()
            .Terminal;
    }
}
