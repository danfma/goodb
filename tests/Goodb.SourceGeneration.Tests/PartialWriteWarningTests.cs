using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Warning <c>ORM585</c> for a mutation that may stay half written (070).</summary>
public sealed class PartialWriteWarningTests
{
    private const string Schema = """
        module app

        function next_id(): Uuid = postgres::"pg_catalog.uuidv7", sqlite::"next_id"

        entity GeneratedParent {
          id: Int @primary @generated
          name: String
        }

        entity FunctionParent {
          id: Uuid @primary @default(next_id())
          name: String
        }

        entity CallerParent {
          id: Uuid @primary
          name: String @unique
        }

        entity Child {
          id: Uuid @primary
          parent: CallerParent
          label: String
        }

        entity Entry {
          id: Uuid @primary
          parent_id: Int
          note: String
        }

        entity Tagged {
          id: Uuid @primary
          tags: Set<String>(table: "tagged_tags")
        }

        record NewEntry {
          id: Uuid
          parent_id: Int
          note: String
        }
        """;

    [Test]
    public async Task Warns_when_a_generated_key_is_bound_without_atomic()
    {
        const string Unit = """
            mutation create_pair(name: String, entry_id: Uuid, note: String) {
              with p = (insert GeneratedParent x { x.name = name } returning x.id)
              insert Entry e { e.id = entry_id; e.parent_id = p; e.note = note }
            }
            """;

        var result = Run(Unit);
        var warning = result.Diagnostics.Single();

        await Assert.That(warning.Id).IsEqualTo("ORM585");
        await Assert.That(warning.Severity).IsEqualTo(DiagnosticSeverity.Warning);

        var message = warning.GetMessage(CultureInfo.InvariantCulture);
        var source = $"{Schema}\n\n{Unit}";
        var span = warning.Location.SourceSpan;

        await Assert.That(source.Substring(span.Start, span.Length)).IsEqualTo("create_pair");
        await Assert.That(message).Contains("'create_pair'");
        await Assert.That(message).Contains("'insert GeneratedParent x'");
        await Assert.That(message).Contains("atomic { ... }");
        await Assert.That(message).Contains("costs nothing");
        await Assert.That(message).Contains("transaction");
        await Assert.That(result.GeneratedTrees).IsNotEmpty();
    }

    [Test]
    public async Task Warns_when_a_delete_count_is_bound_without_atomic()
    {
        const string Unit = """
            mutation purge_and_log(id: Uuid, entry_id: Uuid, note: String) {
              with removed = (delete CallerParent p where p.id == id)
              insert Entry e { e.id = entry_id; e.parent_id = removed; e.note = note }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'delete CallerParent p'");
    }

    [Test]
    public async Task Warns_when_a_table_backed_collection_runs_beside_another_command_without_atomic()
    {
        const string Unit = """
            mutation tag_and_record(id: Uuid, tags: Set<String>, entry_id: Uuid, note: String) {
              insert Tagged t { t.id = id; t.tags = tags }
              insert Entry e { e.id = entry_id; e.parent_id = 1; e.note = note }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'insert Tagged t'");
    }

    [Test]
    public async Task Warns_when_a_list_insert_with_returning_runs_beside_another_command_without_atomic()
    {
        const string Unit = """
            mutation parent_and_entries(id: Uuid, name: String, rows: List<NewEntry>) {
              insert CallerParent p { p.id = id; p.name = name }
              insert Entry e from row in rows {
                e.id = row.id
                e.parent_id = row.parent_id
                e.note = row.note
              }
              returning e
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'insert CallerParent p'");
    }

    [Test]
    public async Task Warns_when_a_default_function_key_is_bound_without_atomic()
    {
        const string Unit = """
            mutation create_with_default(name: String, child_id: Uuid, label: String) {
              with p = (insert FunctionParent x { x.name = name } returning x.id)
              insert CallerParent c { c.id = p; c.name = label }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'insert FunctionParent x'");
    }

    [Test]
    public async Task Warns_when_an_update_binding_may_return_no_row_without_atomic()
    {
        const string Unit = """
            mutation rename_and_log(id: Uuid, name: String, entry_id: Uuid) {
              with updated = (update CallerParent p where p.id == id set { p.name = name } returning p.name)
              insert Entry e { e.id = entry_id; e.parent_id = 1; e.note = updated }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'update CallerParent p'");
    }

    [Test]
    public async Task Warns_when_commands_are_split_across_atomic_and_outside()
    {
        const string Unit = """
            mutation place_with_audit(id: Uuid, other: Uuid, name: String) {
              insert CallerParent a { a.id = id; a.name = name }
              atomic {
                insert CallerParent b { b.id = other; b.name = name }
              }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'insert CallerParent a'");
    }

    [Test]
    public async Task Warns_when_commands_are_in_two_separate_atomic_blocks()
    {
        const string Unit = """
            mutation two_blocks(id: Uuid, other: Uuid, name: String) {
              atomic {
                insert CallerParent a { a.id = id; a.name = name }
              }
              atomic {
                insert CallerParent b { b.id = other; b.name = name }
              }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'insert CallerParent a'");
    }

    [Test]
    public async Task Warns_when_on_conflict_keep_is_bound_without_atomic()
    {
        const string Unit = """
            mutation ensure_and_add_child(parent_id: Uuid, name: String, child_id: Uuid, label: String) {
              with p = (insert CallerParent x matched by x.name { x.id = parent_id; x.name = name } else keep)
              insert Child c { c.id = child_id; c.parent = p; c.label = label }
            }
            """;

        var diagnostics = Run(Unit).Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'insert CallerParent x'");
    }

    [Test]
    public async Task Does_not_warn_when_an_unused_generated_binding_travels_in_one_batch_on_PostgreSQL()
    {
        const string Unit = """
            mutation create_pair_unused(name: String, entry_id: Uuid, note: String) {
              with p = (insert GeneratedParent x { x.name = name })
              insert Entry e { e.id = entry_id; e.parent_id = 1; e.note = note }
            }
            """;

        await Assert.That(Run(Unit).Diagnostics).IsEmpty();
        await Assert.That(Run(Unit, "Goodb.Provider.PostgreSql").Diagnostics).IsEmpty();

        var sqlite = Run(Unit, "Goodb.Provider.Sqlite").Diagnostics;

        await Assert.That(sqlite.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);
    }

    [Test]
    public async Task Does_not_warn_when_caller_keys_go_in_one_batch_on_PostgreSQL()
    {
        const string Unit = """
            mutation create_pair(parent_id: Uuid, name: String, child_id: Uuid, label: String) {
              with p = (insert CallerParent x { x.id = parent_id; x.name = name })
              insert Child c { c.id = child_id; c.parent = p; c.label = label }
            }
            """;

        await Assert.That(Run(Unit).Diagnostics).IsEmpty();
        await Assert.That(Run(Unit, "Goodb.Provider.PostgreSql").Diagnostics).IsEmpty();

        await Assert
            .That(Run(Unit, "Goodb.Provider.PostgreSql", "Goodb.Provider.Sqlite").Diagnostics)
            .IsEmpty();
    }

    [Test]
    public async Task Warns_on_SQLite_alone_even_when_keys_come_from_the_caller()
    {
        const string Unit = """
            mutation create_pair(parent_id: Uuid, name: String, child_id: Uuid, label: String) {
              with p = (insert CallerParent x { x.id = parent_id; x.name = name })
              insert Child c { c.id = child_id; c.parent = p; c.label = label }
            }
            """;

        var diagnostics = Run(Unit, "Goodb.Provider.Sqlite").Diagnostics;

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM585"]);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("SQLite");
    }

    [Test]
    [Arguments("atomic")]
    [Arguments("atomic(mode: \"transaction\")")]
    [Arguments("atomic(mode: \"checkpoint\")")]
    public async Task Does_not_warn_when_all_commands_are_in_one_atomic_block(string opening)
    {
        var unit = $$"""
            mutation create_pair(name: String, entry_id: Uuid, note: String) {
              {{opening}} {
                with p = (insert GeneratedParent x { x.name = name } returning x.id)
                insert Entry e { e.id = entry_id; e.parent_id = p; e.note = note }
              }
            }
            """;

        await Assert.That(Run(unit).Diagnostics).IsEmpty();
        await Assert.That(Run(unit, "Goodb.Provider.Sqlite").Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Does_not_warn_when_mutation_contains_a_checkpoint_block()
    {
        const string Units = """
            mutation audit_and_checkpoint(id: Uuid, other: Uuid, name: String) {
              insert CallerParent a { a.id = id; a.name = name }
              atomic(mode: "checkpoint") {
                insert CallerParent b { b.id = other; b.name = name }
              }
            }

            mutation two_checkpoints(id: Uuid, other: Uuid, name: String) {
              atomic(mode: "checkpoint") {
                insert CallerParent a { a.id = id; a.name = name }
              }
              atomic(mode: "checkpoint") {
                insert CallerParent b { b.id = other; b.name = name }
              }
            }

            mutation checkpoint_then_generated(name: String, entry_id: Uuid, note: String) {
              atomic(mode: "checkpoint") {
                with p = (insert GeneratedParent x { x.name = name } returning x.id)
                insert Entry e { e.id = entry_id; e.parent_id = p; e.note = note }
              }
              insert GeneratedParent y { y.name = name }
            }
            """;

        await Assert.That(Run(Units).Diagnostics).IsEmpty();
        await Assert.That(Run(Units, "Goodb.Provider.Sqlite").Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Does_not_warn_for_a_single_command_even_when_it_makes_several_statements()
    {
        const string Units = """
            mutation one_insert(id: Uuid, name: String) {
              insert CallerParent p { p.id = id; p.name = name }
            }

            mutation one_table_collection(id: Uuid, tags: Set<String>) {
              insert Tagged t { t.id = id; t.tags = tags }
            }

            mutation one_ordered_list(rows: List<NewEntry>) {
              insert Entry e from row in rows {
                e.id = row.id
                e.parent_id = row.parent_id
                e.note = row.note
              }
              returning e
              order by row
            }
            """;

        await Assert.That(Run(Units).Diagnostics).IsEmpty();
        await Assert.That(Run(Units, "Goodb.Provider.Sqlite").Diagnostics).IsEmpty();
    }

    [Test]
    public async Task Adding_a_SQLite_provider_reference_is_seen_on_the_next_incremental_run()
    {
        const string Unit = """
            mutation create_pair(parent_id: Uuid, name: String, child_id: Uuid, label: String) {
              with p = (insert CallerParent x { x.id = parent_id; x.name = name })
              insert Child c { c.id = child_id; c.parent = p; c.label = label }
            }
            """;

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{Unit}")
        );

        var alone = CSharpCompilation.Create("Tests");

        var withSqlite = alone.AddReferences(
            CSharpCompilation.Create("Goodb.Provider.Sqlite").ToMetadataReference()
        );

        var first = driver.RunGenerators(alone);
        var second = first.RunGenerators(withSqlite);

        await Assert.That(first.GetRunResult().Diagnostics).IsEmpty();

        await Assert
            .That(second.GetRunResult().Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(["ORM585"]);
    }

    private static GeneratorDriverRunResult Run(string units, params string[] providers)
    {
        var references = providers.Select(x => CSharpCompilation.Create(x).ToMetadataReference());
        var compilation = CSharpCompilation.Create("Tests", references: references);

        return GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n\n{units}"))
            .RunGenerators(compilation)
            .GetRunResult();
    }
}
