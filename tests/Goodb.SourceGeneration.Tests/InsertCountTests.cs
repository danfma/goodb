using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An insert without <c>returning</c> counts its written rows and emits no <c>RETURNING</c> (081).</summary>
public sealed class InsertCountTests
{
    private const string Commands = "global::Goodb.Abstractions.Querying.PolicyCommands.";

    [Test]
    public async Task Plain_insert_without_returning_returns_int_and_emits_no_RETURNING()
    {
        var result = UnitRun.Of(
            """
            mutation add_author(id: Uuid, name: String) {
              insert Author a { a.id = id, a.name = name }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> AddAuthor(");

        await Assert
            .That(commands)
            .Contains("return await __session.ExecuteWriteAsync(__statement, cancellationToken)");

        await Assert.That(commands).DoesNotContain("RETURNING");
    }

    [Test]
    public async Task Plain_insert_with_returning_returns_entity_and_emits_RETURNING()
    {
        var result = UnitRun.Of(
            """
            mutation add_author(id: Uuid, name: String) {
              insert Author a { a.id = id, a.name = name } returning a
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<Author> AddAuthor(");

        await Assert.That(commands).Contains("ExecuteCommandAsync(");
        await Assert.That(commands).Contains("RETURNING");
    }

    [Test]
    public async Task Plain_insert_with_generated_key_and_no_returning_compiles_quietly_and_counts()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app;

                    entity Ticket {
                      id: Int @primary @generated;
                      title: String;
                    }

                    mutation create_ticket(title: String) {
                      insert Ticket t { t.title = title }
                    }

                    mutation create_ticket_id(title: String) {
                      insert Ticket t { t.title = title } returning t.id
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> CreateTicket(");

        await Assert.That(commands).Contains("ExecuteWriteAsync(");
        await Assert.That(commands).Contains("ExecuteCommandAsync(");
    }

    [Test]
    public async Task Conflict_discard_and_update_without_returning_return_non_nullable_int_without_RETURNING()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app;

                    entity Item {
                      id: Uuid @primary;
                      code: String @unique;
                      price: Int;
                    }

                    mutation add_discard(id: Uuid, code: String, price: Int) {
                      insert Item i matched by i.code { i.id = id, i.code = code, i.price = price }
                      else discard
                    }

                    mutation add_update(id: Uuid, code: String, price: Int) {
                      insert Item i matched by i.code { i.id = id, i.code = code, i.price = price }
                      else update { i.price = price }
                    }

                    mutation add_update_if(id: Uuid, code: String, price: Int) {
                      insert Item i matched by i.code { i.id = id, i.code = code, i.price = price }
                      else update if i.price < price { i.price = price }
                    }

                    mutation add_discard_returning(id: Uuid, code: String, price: Int) {
                      insert Item i matched by i.code { i.id = id, i.code = code, i.price = price }
                      else discard
                      returning i
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> AddDiscard(");

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> AddUpdate(");

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> AddUpdateIf(");

        await Assert
            .That(commands)
            .Contains(
                "public async global::System.Threading.Tasks.ValueTask<Item?> AddDiscardReturning("
            );

        await Assert.That(commands).DoesNotContain("ValueTask<int?>");
    }

    [Test]
    public async Task Else_keep_still_requires_returning_or_binding()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/app.goql",
                    """
                    module app;

                    entity Item {
                      id: Uuid @primary;
                      code: String @unique;
                    }

                    mutation add_keep_bare(id: Uuid, code: String) {
                      insert Item i matched by i.code { i.id = id, i.code = code }
                      else keep
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM581");
    }

    [Test]
    public async Task With_binding_of_insert_without_returning_stays_its_primary_key()
    {
        var result = UnitRun.Of(
            """
            mutation create_pair(author_id: Uuid, article_id: Uuid, name: String, title: String) {
              atomic {
                with a = (insert Author x { x.id = author_id, x.name = name })
                insert Article p {
                  p.id = article_id,
                  p.title = title,
                  p.words = 1,
                  p.price = 10,
                  p.done = false,
                  p.created = std::now(),
                  p.order = 1,
                  p.writer = a
                }
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> CreatePair(");

        await Assert.That(commands).Contains("RETURNING \"id\"");
        await Assert.That(commands).Contains(".AddCount(");
    }

    [Test]
    public async Task Plain_insert_without_returning_needs_only_Insert_policy_command()
    {
        var result = GeneratorTestHarness
            .CreateDriver(
                new TestAdditionalText(
                    "schema/school.goql",
                    """
                    module school;

                    session tenant_id: Uuid;

                    @postgres::policy(tenant_id == session::tenant_id)
                    @postgres::policy(true, to: "writer", for: "insert")
                    entity Log {
                      id: Uuid @primary;
                      tenant_id: Uuid @default(session::tenant_id);
                      message: String;
                    }

                    mutation record_log(id: Uuid, message: String) {
                      insert Log l { l.id = id, l.message = message }
                    }
                    """
                )
            )
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert
            .That(commands)
            .Contains(
                $"PolicedCommands = [new(global::Schema.School.LogBinding.Policed, {Commands}Insert)]"
            );

        await Assert.That(commands).DoesNotContain($"{Commands}Select");
    }

    [Test]
    public async Task Unnamed_preceding_inserts_emit_no_RETURNING()
    {
        var result = UnitRun.Of(
            """
            mutation add_two(first: Uuid, second: Uuid, a: String, b: String) {
              atomic {
                insert Author x { x.id = first, x.name = a }
                insert Author y { y.id = second, y.name = b }
              }
            }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();

        var commands = CommandsTree(result);

        await Assert.That(commands).DoesNotContain("RETURNING");

        await Assert
            .That(commands)
            .Contains("public async global::System.Threading.Tasks.ValueTask<int> AddTwo(");
    }

    private static string CommandsTree(Microsoft.CodeAnalysis.GeneratorDriverRunResult result) =>
        result.GeneratedTrees.Single(x => x.FilePath.Contains("Commands.")).ToString();
}
