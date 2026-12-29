using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>SQL emission, signatures, and diagnostics (ORM650–ORM654) for bounded <c>update … order by … take … skip locked</c>.</summary>
public sealed class BoundedUpdateTests
{
    private const string Schema = """
        module app;

        entity Owner {
          id: Int @primary;
          name: String;
        }

        entity Job {
          id: Int @primary;
          status: String;
          run_at: Int;
          worker: String?;
          owner: Owner?;
          version: Int @concurrency;
          tags: Set<String>(table: "job_tag");
        }

        entity ShardJob {
          shard: String;
          seq: Int;
          status: String;
          priority: Int;

          rules {
            primary(shard, seq);
          }
        }

        entity Keyless {
          status: String;
        }
        """;

    [Test]
    public async Task Emits_materialized_CTE_with_for_update_skip_locked_on_PostgreSql_and_list_return()
    {
        var source =
            Schema
            + """

                mutation claim_jobs(count: Int, worker: String) {
                  update Job j
                  where j.status == "ready"
                  order by j.run_at
                  take count
                  skip locked
                  set {
                    j.status = "running"
                    j.worker = worker
                  }
                  returning j
                }
                """;

        var (generated, diagnostics) = Generate(source);

        await Assert.That(diagnostics).IsEmpty();

        await Assert
            .That(generated)
            .Contains("ValueTask<global::System.Collections.Generic.IReadOnlyList<Job>> ClaimJobs");

        await Assert
            .That(generated)
            .Contains(
                "WITH \"__chosen\" AS MATERIALIZED (SELECT \"j\".\"id\" AS \"__k0\" FROM \"app\".\"job\" AS \"j\" WHERE \"j\".\"status\" = $1 ORDER BY \"j\".\"run_at\" ASC LIMIT $2 FOR UPDATE OF \"j\" SKIP LOCKED)"
            );

        await Assert
            .That(generated)
            .Contains(
                "UPDATE \"app\".\"job\" AS \"j\" SET \"status\" = $3, \"worker\" = $4, \"version\" = \"version\" + 1 FROM \"__chosen\" WHERE \"j\".\"id\" = \"__chosen\".\"__k0\" RETURNING"
            );

        await Assert.That(generated).Contains("uses 'skip locked'");
        await Assert.That(generated).Contains("ThrowIfNegative(count");
        await Assert.That(generated).Contains("QueryListAsync");
        await Assert.That(generated).DoesNotContain("LocksRows = true");
    }

    [Test]
    public async Task Emits_for_update_without_skip_locked_on_PostgreSql_and_no_sqlite_refusal()
    {
        var source =
            Schema
            + """

                mutation claim_waiting(count: Int, worker: String) {
                  update Job j
                  where j.status == "ready"
                  order by j.run_at descending
                  take count
                  set { j.status = "running", j.worker = worker }
                  returning j.id
                }
                """;

        var (generated, diagnostics) = Generate(source);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("FOR UPDATE OF \"j\")");
        await Assert.That(generated).DoesNotContain("SKIP LOCKED");
        await Assert.That(generated).DoesNotContain("uses 'skip locked'");

        await Assert
            .That(generated)
            .Contains(
                "WITH \"__chosen\" AS MATERIALIZED (SELECT \"j\".\"id\" AS \"__k0\" FROM \"app.job\" AS \"j\" WHERE \"j\".\"status\" = @p1 ORDER BY \"j\".\"run_at\" DESC LIMIT @p2)"
            );

        await Assert
            .That(generated)
            .Contains(
                "ValueTask<global::System.Collections.Generic.IReadOnlyList<int>> ClaimWaiting"
            );
    }

    [Test]
    public async Task Emits_count_return_without_returning_and_list_return_for_take_1_with_returning()
    {
        var source =
            Schema
            + """

                mutation claim_count(count: Int) {
                  update Job j
                  where j.status == "ready"
                  take count
                  set { j.status = "running" }
                }

                mutation claim_one_optional() {
                  update Job j
                  where j.status == "ready"
                  take 1
                  set { j.status = "running" }
                  returning j.worker
                }
                """;

        var (generated, diagnostics) = Generate(source);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("ValueTask<int> ClaimCount");
        await Assert.That(generated).Contains("ExecuteWriteAsync");

        await Assert
            .That(generated)
            .Contains(
                "ValueTask<global::System.Collections.Generic.IReadOnlyList<string?>> ClaimOneOptional"
            );

        await Assert.That(generated).Contains("QueryListAsync");
    }

    [Test]
    public async Task Composite_primary_key_joins_every_column_in_CTE_and_update()
    {
        var source =
            Schema
            + """

                mutation claim_shards(count: Int) {
                  update ShardJob s
                  where s.status == "ready"
                  order by s.priority descending
                  take count
                  skip locked
                  set { s.status = "running" }
                  returning s
                }
                """;

        var (generated, diagnostics) = Generate(source);

        await Assert.That(diagnostics).IsEmpty();

        await Assert
            .That(generated)
            .Contains("SELECT \"s\".\"shard\" AS \"__k0\", \"s\".\"seq\" AS \"__k1\"");

        await Assert
            .That(generated)
            .Contains(
                "WHERE \"s\".\"shard\" = \"__chosen\".\"__k0\" AND \"s\".\"seq\" = \"__chosen\".\"__k1\""
            );
    }

    [Test]
    [Arguments(
        "update Job j where j.status == \"ready\" order by j.run_at set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" skip locked set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" order by j.run_at skip locked set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" skip 5 take 1 set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" take 1 skip 5 set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" take 1 order by j.run_at set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" order by j.run_at order by j.id take 1 set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" take 1 take 2 set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" take 1 skip locked skip locked set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" take 1 where j.id > 0 set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" skip locked take 1 set { j.status = \"running\" }",
        "ORM650"
    )]
    [Arguments("delete Job j where j.status == \"ready\" take 1", "ORM650")]
    [Arguments("delete Job j where j.status == \"ready\" order by j.run_at take 1", "ORM650")]
    [Arguments("delete Job j where j.status == \"ready\" skip locked", "ORM650")]
    [Arguments(
        "update Job j matched by j.id == 1 take 1 { j.status = \"running\" } else insert { j.status = \"running\", j.run_at = 0 }",
        "ORM651"
    )]
    [Arguments(
        "update Job j where j.status == \"ready\" take 1 matched by j.id == 1 { j.status = \"running\" } else insert { j.status = \"running\", j.run_at = 0 }",
        "ORM651"
    )]
    [Arguments(
        "update Keyless k where k.status == \"ready\" take 1 set { k.status = \"done\" }",
        "ORM653"
    )]
    public async Task Invalid_bounded_update_forms_report_expected_diagnostic(
        string body,
        string code
    )
    {
        var source = Schema + $"\nmutation bad() {{ {body} }}\n";
        var (_, diagnostics) = Generate(source);

        await Assert.That(diagnostics.Any(x => x.Id == code)).IsTrue();
    }

    [Test]
    public async Task Bounded_update_writing_a_collection_table_reports_ORM652()
    {
        var source =
            Schema
            + """

                mutation bad(tags: Set<String>) {
                  update Job j
                  where j.status == "ready"
                  take 1
                  set { j.tags = tags }
                }
                """;

        var (_, diagnostics) = Generate(source);

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM652"]);
    }

    [Test]
    public async Task Skip_locked_reports_ORM654_only_when_project_runs_on_Sqlite_alone()
    {
        var source =
            Schema
            + """

                mutation claim(count: Int) {
                  update Job j
                  where j.status == "ready"
                  take count
                  skip locked
                  set { j.status = "running" }
                }
                """;

        var sqliteOnly = IdsReferencing(source, "Goodb.Provider.Sqlite");
        var both = IdsReferencing(source, "Goodb.Provider.PostgreSql", "Goodb.Provider.Sqlite");
        var postgresOnly = IdsReferencing(source, "Goodb.Provider.PostgreSql");

        await Assert.That(sqliteOnly).IsEquivalentTo(["ORM654"]);
        await Assert.That(both).IsEmpty();
        await Assert.That(postgresOnly).IsEmpty();
    }

    [Test]
    public async Task Take_without_skip_locked_builds_on_Sqlite_alone()
    {
        var source =
            Schema
            + """

                mutation claim(count: Int) {
                  update Job j
                  where j.status == "ready"
                  order by j.run_at
                  take count
                  set { j.status = "running" }
                }
                """;

        var sqliteOnly = IdsReferencing(source, "Goodb.Provider.Sqlite");

        await Assert.That(sqliteOnly).IsEmpty();
    }

    [Test]
    public async Task Returning_list_cannot_be_bound_in_with_while_count_can()
    {
        var bad =
            Schema
            + """

                mutation bad_bind(count: Int) {
                  with ids = (
                    update Job j
                    where j.status == "ready"
                    take count
                    set { j.status = "running" }
                    returning j.id
                  )
                  update Job x where x.id == ids set { x.status = "done" }
                }
                """;

        var good =
            Schema
            + """

                mutation good_bind(count: Int) {
                  atomic {
                    with n = (
                      update Job j
                      where j.status == "ready"
                      take count
                      set { j.status = "running" }
                    )
                    update Job x where x.run_at == n set { x.status = "done" }
                  }
                }
                """;

        var (_, badDiags) = Generate(bad);
        var (_, goodDiags) = Generate(good);

        await Assert.That(badDiags.Any(x => x.Id == "ORM045")).IsTrue();
        await Assert.That(goodDiags).IsEmpty();
    }

    [Test]
    public async Task Words_remain_free_as_names()
    {
        const string Source = """
            module app;

            entity Task {
              id: Int @primary;
              order: Int;
              by: String;
              take: Int;
              skip: Int;
              locked: Bool;
            }

            mutation claim(take: Int, locked: Bool) {
              update Task order
              where order.locked == locked
              order by order.order
              take take
              skip locked
              set { order.locked = true, order.skip = order.take }
              returning order
            }
            """;

        var (_, diagnostics) = Generate(Source);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Order_by_navigation_joins_inside_CTE_and_locks_only_target_alias()
    {
        var source =
            Schema
            + """

                mutation claim_by_owner(count: Int) {
                  update Job j
                  where j.status == "ready"
                  order by j.owner.name
                  take count
                  skip locked
                  set { j.status = "running" }
                  returning j.id
                }
                """;

        var (generated, diagnostics) = Generate(source);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("LEFT JOIN \"app\".\"owner\"");
        await Assert.That(generated).Contains("FOR UPDATE OF \"j\" SKIP LOCKED");
    }

    [Test]
    public async Task Alias_named_double_underscore_chosen_does_not_collide_with_CTE()
    {
        var source =
            Schema
            + """

                mutation claim_with_chosen_alias() {
                  update Job __chosen
                  where __chosen.status == "ready"
                  take 1
                  set { __chosen.status = "running" }
                }
                """;

        var (generated, diagnostics) = Generate(source);

        await Assert.That(diagnostics).IsEmpty();

        await Assert
            .That(generated)
            .Contains("WITH \"__chosen_rows\" AS MATERIALIZED (SELECT \"__chosen\".\"id\"");

        await Assert
            .That(generated)
            .Contains(
                "FROM \"__chosen_rows\" WHERE \"__chosen\".\"id\" = \"__chosen_rows\".\"__k0\""
            );
    }

    [Test]
    [Arguments(
        "mutation bad(count: Int) { update Job j where j.status == \"ready\" take count when count set { j.status = \"running\" } }"
    )]
    [Arguments(
        "mutation bad(count: Int) { with n = (update Job j where j.status == \"ready\" take count when count set { j.status = \"running\" }) update Job x where x.run_at == n set { x.status = \"done\" } }"
    )]
    [Arguments(
        "mutation bad(count: Int) { update Job j where j.status == \"ready\" take count when 123 set { j.status = \"running\" } }"
    )]
    public async Task When_after_take_in_mutation_reports_ORM650(string mutation)
    {
        var (_, diagnostics) = Generate(Schema + "\n" + mutation + "\n");

        await Assert.That(diagnostics.Any(x => x.Id == "ORM650")).IsTrue();
    }

    [Test]
    public async Task Take_referencing_a_with_binding_reports_clear_message()
    {
        var source =
            Schema
            + """

                mutation bad_take_binding() {
                  atomic {
                    with n = (update Job j where j.status == "ready" take 1 set { j.status = "running" })
                    update Job j
                    where j.status == "ready"
                    take n
                    set { j.status = "running" }
                  }
                }
                """;

        var (_, diagnostics) = Generate(source);

        await Assert.That(diagnostics).Count().IsEqualTo(1);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'take' takes an integer");
    }

    [Test]
    public async Task Preceding_bounded_update_reports_ORM652_with_mutation_name_and_ORM653_and_ORM654()
    {
        var withCollection =
            Schema
            + """

                mutation claim_outer(tags: Set<String>) {
                  atomic {
                    with n = (
                      update Job j
                      where j.status == "ready"
                      take 1
                      set { j.tags = tags }
                    )
                    update Job j where j.run_at == n set { j.status = "done" }
                  }
                }
                """;

        var withKeyless =
            Schema
            + """

                mutation claim_keyless() {
                  atomic {
                    with n = (
                      update Keyless k
                      where k.status == "ready"
                      take 1
                      set { k.status = "done" }
                    )
                    update Job j where j.run_at == n set { j.status = "done" }
                  }
                }
                """;

        var withSkipLocked =
            Schema
            + """

                mutation claim_sqlite() {
                  atomic {
                    with n = (
                      update Job j
                      where j.status == "ready"
                      take 1
                      skip locked
                      set { j.status = "running" }
                    )
                    update Job j where j.run_at == n set { j.status = "done" }
                  }
                }
                """;

        var (_, collectionDiags) = Generate(withCollection);
        var (_, keylessDiags) = Generate(withKeyless);
        var sqliteIds = IdsReferencing(withSkipLocked, "Goodb.Provider.Sqlite");

        await Assert.That(collectionDiags.Select(x => x.Id)).IsEquivalentTo(["ORM652"]);

        await Assert
            .That(collectionDiags[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("Mutation 'claim_outer'");

        await Assert.That(keylessDiags.Select(x => x.Id)).IsEquivalentTo(["ORM653"]);
        await Assert.That(sqliteIds).IsEquivalentTo(["ORM654"]);
    }

    private static (string Generated, IReadOnlyList<Diagnostic> Diagnostics) Generate(string source)
    {
        var compilation = CSharpCompilation.Create(
            "TestApp",
            references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var driver = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(compilation);

        var result = driver.GetRunResult().Results[0];

        var generated = string.Join(
            "\n",
            result.GeneratedSources.Select(x => x.SourceText.ToString())
        );

        return (generated, result.Diagnostics);
    }

    private static List<string> IdsReferencing(string source, params string[] assemblies)
    {
        var references = new List<MetadataReference>
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        };

        foreach (var assembly in assemblies)
        {
            references.Add(
                CSharpCompilation
                    .Create(
                        assembly,
                        options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                    )
                    .ToMetadataReference()
            );
        }

        var compilation = CSharpCompilation.Create(
            "TestApp",
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        var driver = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", source))
            .RunGenerators(compilation);

        return driver.GetRunResult().Results[0].Diagnostics.Select(x => x.Id).ToList();
    }
}
