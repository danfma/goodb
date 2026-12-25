using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 002 US1 (T011): an authored `insert` command compiles to a `{Module}Commands` ISession extension method
// (C# 14 extension block) carrying build-time INSERT … RETURNING SQL on a CompiledCommand<T>.
public sealed class CommandEmitTests
{
    private const string Schema = """
        module catalog;

        entity Widget {
          id: Uuid { constraint primary; }
          name: String;
          quantity: Int;
        }
        """;

    private const string Commands = """
        module catalog;

        mutation create_widget(@id: Uuid, @name: String, @quantity: Int) {
          insert Widget w {
            w.id = @id
            w.name = @name
            w.quantity = @quantity
          }
        }
        """;

    private static string Run()
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/catalog.goql", Schema),
            new TestAdditionalText("schema/catalog.goql", Commands)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        return string.Join(
            "\n",
            driver
                .GetRunResult()
                .Results.SelectMany(r => r.GeneratedSources)
                .Select(s => s.SourceText.ToString())
        );
    }

    [Test]
    public async Task Insert_command_emits_session_extension_with_returning_sql()
    {
        var generated = Run();

        await Assert.That(generated).Contains("public static partial class CatalogCommands");
        await Assert
            .That(generated)
            .Contains("extension(global::Goodb.Abstractions.Sessions.ISession __session)");
        await Assert
            .That(generated)
            .Contains(
                "global::System.Threading.Tasks.ValueTask<Widget> CreateWidget(global::System.Guid id, string name, int quantity,"
            );
        // Build-time, schema-qualified INSERT … RETURNING.
        await Assert
            .That(generated)
            .Contains(
                "INSERT INTO \"catalog\".\"widget\" (\"id\", \"name\", \"quantity\") VALUES ($1, $2, $3) RETURNING \"id\", \"name\", \"quantity\""
            );

        await Assert
            .That(generated)
            .Contains(
                "new global::Goodb.Abstractions.Querying.CompiledCommand<Widget>(__statement, static reader => new Widget(reader))"
            );

        await Assert
            .That(generated)
            .Contains("session.ExecuteCommandAsync(__command, cancellationToken)");
    }

    private static string RunWith(string commands)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/catalog.goql", Schema),
            new TestAdditionalText("schema/catalog.goql", commands)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        return string.Join(
            "\n",
            driver
                .GetRunResult()
                .Results.SelectMany(r => r.GeneratedSources)
                .Select(s => s.SourceText.ToString())
        );
    }

    // 003 T015/FR-017: `returning alias` shapes the result as the full entity (the default shape, made explicit).
    [Test]
    public async Task Insert_returning_entity_emits_entity_result()
    {
        var generated = RunWith(
            "module catalog;\nmutation create_widget(@id: Uuid, @name: String, @quantity: Int) { insert Widget w { w.id = @id w.name = @name w.quantity = @quantity } returning w }"
        );

        await Assert
            .That(generated)
            .Contains("global::System.Threading.Tasks.ValueTask<Widget> CreateWidget(");
        await Assert.That(generated).Contains("RETURNING \"id\", \"name\", \"quantity\"");
    }

    // 003 T015/FR-017: `returning alias.member` shapes a scalar result (RETURNING one column, read column 0).
    [Test]
    public async Task Insert_returning_scalar_emits_scalar_result()
    {
        var generated = RunWith(
            "module catalog;\nmutation create_widget(@id: Uuid, @name: String, @quantity: Int) { insert Widget w { w.id = @id w.name = @name w.quantity = @quantity } returning w.id }"
        );

        await Assert
            .That(generated)
            .Contains(
                "global::System.Threading.Tasks.ValueTask<global::System.Guid> CreateWidget("
            );
        await Assert.That(generated).Contains("VALUES ($1, $2, $3) RETURNING \"id\"");
        await Assert.That(generated).Contains("reader.GetValue<global::System.Guid>(0)");
    }

    // 003 T015/FR-017: `returning { … }` shapes a distinct projection record exposing exactly those members.
    [Test]
    public async Task Insert_returning_projection_emits_distinct_record()
    {
        var generated = RunWith(
            "module catalog;\nmutation create_widget(@id: Uuid, @name: String, @quantity: Int) { insert Widget w { w.id = @id w.name = @name w.quantity = @quantity } returning { w.id, w.name } }"
        );

        await Assert
            .That(generated)
            .Contains(
                "public sealed record CreateWidgetResult(global::System.Guid Id, string Name);"
            );
        await Assert
            .That(generated)
            .Contains("global::System.Threading.Tasks.ValueTask<CreateWidgetResult> CreateWidget(");
        await Assert.That(generated).Contains("RETURNING \"id\", \"name\"");
    }

    // 003 T015/FR-017: an `update … returning alias` RETURNs the entity (UPDATE … RETURNING), not a count.
    [Test]
    public async Task Update_returning_entity_emits_update_returning()
    {
        var generated = RunWith(
            "module catalog;\nmutation bump_widget(@id: Uuid, @quantity: Int) { update Widget w where w.id == @id set { w.quantity = @quantity } returning w }"
        );

        await Assert
            .That(generated)
            .Contains("global::System.Threading.Tasks.ValueTask<Widget?> BumpWidget(");
        await Assert
            .That(generated)
            .Contains(
                "UPDATE \"catalog\".\"widget\" SET \"quantity\" = $1 WHERE \"id\" = $2 RETURNING \"id\", \"name\", \"quantity\""
            );
    }

    // 003 T015/FR-017: a `delete … returning alias.member` RETURNs a scalar (DELETE … RETURNING one column).
    [Test]
    public async Task Delete_returning_scalar_emits_delete_returning()
    {
        var generated = RunWith(
            "module catalog;\nmutation drop_widget(@id: Uuid) { delete Widget w where w.id == @id returning w.id }"
        );

        await Assert
            .That(generated)
            .Contains("global::System.Threading.Tasks.ValueTask<global::System.Guid?> DropWidget(");
        await Assert
            .That(generated)
            .Contains("DELETE FROM \"catalog\".\"widget\" WHERE \"id\" = $1 RETURNING \"id\"");

        await Assert
            .That(generated)
            .Contains("session.QuerySingleOrDefaultAsync(__query, cancellationToken)");
    }

    // 003 T037/T038/FR-020: a command assigns a single ref via `alias.ref = expr`, writing the `<ref>_id`
    // foreign-key column.
    [Test]
    public async Task Insert_assigning_a_ref_writes_the_fk_column()
    {
        const string refSchema = """
            module app;

            entity User { id: Uuid { constraint primary; } name: String; }
            entity Post { id: Uuid { constraint primary; } title: String; author: User; }
            """;

        const string commands =
            "module app;\nmutation create_post(@id: Uuid, @title: String, @author: Uuid) { insert Post p { p.id = @id p.title = @title p.author = @author } }";

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", refSchema),
            new TestAdditionalText("schema/app.goql", commands)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        var generated = string.Join(
            "\n",
            driver
                .GetRunResult()
                .Results.SelectMany(r => r.GeneratedSources)
                .Select(s => s.SourceText.ToString())
        );

        // The ref `p.author = author` writes the `author_id` FK column (raw-string INSERT, real quotes).
        await Assert
            .That(generated)
            .Contains(
                "INSERT INTO \"app\".\"post\" (\"id\", \"title\", \"author_id\") VALUES ($1, $2, $3)"
            );
        // CREATE TABLE (raw-string DDL, real quotes) carries the FK column too.
        await Assert.That(generated).Contains("\"author_id\" uuid");
    }

    // 003 T040/T041/T042/FR-021/FR-022: a `with name = (command)` block runs each binding as its own
    // statement (result → C# local), then the terminal command; a `with`-bound id flows into a child FK.
    [Test]
    public async Task With_block_flows_bound_id_into_child_fk()
    {
        const string refSchema = """
            module app;

            entity User { id: Uuid { constraint primary; } name: String; }
            entity Post { id: Uuid { constraint primary; } title: String; author: User; }
            """;

        const string commands =
            "module app;\nmutation create_user_with_post(@uid: Uuid, @name: String, @pid: Uuid, @title: String) { with u = (insert User x { x.id = @uid x.name = @name }) insert Post p { p.id = @pid p.title = @title p.author = u } returning p.id }";

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", refSchema),
            new TestAdditionalText("schema/app.goql", commands)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        var generated = string.Join(
            "\n",
            driver
                .GetRunResult()
                .Results.SelectMany(r => r.GeneratedSources)
                .Select(s => s.SourceText.ToString())
        );

        // Terminal `returning p.id` → ValueTask<Guid>.
        await Assert
            .That(generated)
            .Contains(
                "global::System.Threading.Tasks.ValueTask<global::System.Guid> CreateUserWithPost("
            );
        // Binding `with u = (insert User …)` → its own statement + a local `u` materialized as the inserted PK.
        await Assert
            .That(generated)
            .Contains(
                "INSERT INTO \"app\".\"user\" (\"id\", \"name\") VALUES ($1, $2) RETURNING \"id\""
            );
        await Assert.That(generated).Contains("var u = await __session.ExecuteCommandAsync(");
        await Assert
            .That(generated)
            .Contains(
                "global::Goodb.Abstractions.Querying.CompiledCommand<global::System.Guid>(__statement_u"
            );

        // Terminal writes the FK column; the `p.author = u` value binds the local `u`.
        await Assert
            .That(generated)
            .Contains(
                "INSERT INTO \"app\".\"post\" (\"id\", \"title\", \"author_id\") VALUES ($1, $2, $3) RETURNING \"id\""
            );
        await Assert.That(generated).Contains("__writer.Write(3, u);");
        // The statements succeed or fail together, inside the caller's transaction or one of the unit's own (017).
        await Assert.That(generated).Contains("await __session.JoinOrBeginTransactionAsync(");
        await Assert.That(generated).Contains("await __transaction.CommitAsync(");
    }
}
