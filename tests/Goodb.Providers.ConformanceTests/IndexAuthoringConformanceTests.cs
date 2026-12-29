using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>Feature 063: the migrations that <c>create</c> writes for the indexes of a schema, on both databases.</summary>
public sealed class IndexAuthoringConformanceTests
{
    private const string Plain = """
        module shop;
        entity Customer { id: Int @primary; }
        entity Sale {
          id: Int @primary;
          status: String;
          at: Int;
          code: String;
          deleted_at: Int?;
          buyer: Customer?;
          tags: List<String>;
        }
        """;

    private const string Indexed = """
        module shop;
        entity Customer { id: Int @primary; }
        entity Sale {
          id: Int @primary;
          status: String @index;
          at: Int;
          code: String;
          deleted_at: Int?;
          buyer: Customer? @index;
          tags: List<String> @postgres::index(using: "gin");

          rules {
            index(status, at desc);
            index(at, where: status == "open", name: "ix_open");
            unique(code, where: deleted_at is null);
            postgres::index(code, include: (status, at));
          }
        }
        """;

    // Another condition, another option, one index fewer, and a member that goes with the indexes over it.
    private const string Changed = """
        module shop;
        entity Customer { id: Int @primary; }
        entity Sale {
          id: Int @primary;
          at: Int;
          code: String;
          deleted_at: Int?;
          buyer: Customer? @index(name: "ix_buyer");
          tags: List<String>;

          rules {
            index(at, where: at > 0, name: "ix_open");
            unique(code, where: deleted_at is null);
            postgres::index(code, include: (at));
          }
        }
        """;

    [Test]
    public async Task Create_writes_each_index_of_a_new_table_and_nothing_the_second_time()
    {
        var migrations = Authored(Indexed);

        await Assert.That(migrations[0]).Contains("index(status, at desc);");
        await Assert.That(migrations[0]).Contains("unique(code, where: deleted_at is null);");
        await Assert.That(IsUnchanged(Indexed, migrations)).IsTrue();
        await AppliesToBothAsync(migrations);
    }

    [Test]
    public async Task Create_adds_removes_and_restates_the_indexes_of_a_table_that_is_there()
    {
        var migrations = Authored(Plain, Indexed, Changed, Plain);

        await Assert.That(migrations[1]).Contains("add index(status, at desc);");

        await Assert
            .That(migrations[1])
            .Contains("Rows that exist may not satisfy this; apply fails then (ORM244).");

        await Assert.That(migrations[2]).Contains("remove index(name: \"sale_tags_idx\");");

        // What reads a member that goes is gone with it, and no line removes it.
        await Assert.That(migrations[2]).DoesNotContain("remove index(name: \"ix_open\")");
        await Assert.That(migrations[2]).DoesNotContain("remove index(name: \"sale_status_idx\")");
        await Assert.That(IsUnchanged(Changed, migrations[..3])).IsTrue();

        for (var count = 2; count <= migrations.Length; count++)
        {
            await AppliesToBothAsync(migrations[..count]);
        }
    }

    // Declarations that say the same are one index, named or not: it is written and removed once.
    [Test]
    [Arguments("@index @index")]
    [Arguments("@index @index(name: \"sale_at_idx\")")]
    public async Task Create_writes_one_line_for_the_declarations_of_one_index(string twice)
    {
        var repeated = Plain.Replace("at: Int;", $"at: Int {twice};");

        var migrations = Authored(Plain, repeated, Plain);

        await Assert.That(migrations[1].Split("add index").Length - 1).IsEqualTo(1);
        await Assert.That(migrations[2].Split("remove index").Length - 1).IsEqualTo(1);
        await AppliesToBothAsync(migrations[..2]);
        await AppliesToBothAsync(migrations);
    }

    // Shared columns in indexes and include: agree across create, replay, apply, and EnsureCreated on both databases.
    [Test]
    public async Task Create_and_apply_agree_on_indexes_over_shared_references()
    {
        const string Base = """
            module shop;
            entity Child { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }
            entity Room { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }
            entity Stay {
              id: Int @primary;
              tenant_id: Int;
              child: Child by (tenant_id shared, id);
              room: Room by (tenant_id shared, id);
              starts_at: Int;
              live: Bool;
            }
            """;

        const string WithShort = """
            module shop;
            entity Child { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }
            entity Room { tenant_id: Int; id: Int; rules { primary(tenant_id, id); } }
            entity Stay {
              id: Int @primary;
              tenant_id: Int;
              child: Child by (tenant_id shared, id);
              room: Room by (tenant_id shared, id);
              starts_at: Int;
              live: Bool;

              rules {
                index(child, room);
                unique(tenant_id, child, room, where: live);
                postgres::index(child, include: (room));
                postgres::index(starts_at, include: (child, room));
              }
            }
            """;

        // Writing tenant_id explicitly before child, room produces the exact same columns and index name.
        var withExplicit = WithShort.Replace(
            "index(child, room);",
            "index(tenant_id, child, room);"
        );

        var migrations = Authored(Base, WithShort, Base);

        await Assert.That(migrations[1]).Contains("add index(child, room);");

        await Assert
            .That(migrations[1])
            .Contains("add unique(tenant_id, child, room, where: live);");

        await Assert.That(migrations[1]).Contains("add postgres::index(child, include: (room));");

        await Assert
            .That(migrations[2])
            .Contains("remove index(name: \"stay_tenant_id_child_id_room_id_idx\");");

        await Assert
            .That(migrations[2])
            .Contains("remove index(name: \"stay_tenant_id_child_id_room_id_key\");");

        await Assert.That(IsUnchanged(WithShort, migrations[..2])).IsTrue();
        await Assert.That(IsUnchanged(withExplicit, migrations[..2])).IsTrue();

        await AppliesToBothAsync(migrations[..2]);
        await AppliesToBothAsync(migrations);
    }

    // The migration that 'create' writes to each schema in turn; its 'keep' of a member is turned into a 'drop'.
    private static string[] Authored(params string[] schemas)
    {
        var migrations = new List<string>();

        foreach (var schema in schemas)
        {
            var text = Plan(schema, [.. migrations]).Text;
            migrations.Add(text.Replace("keep ", "drop ").Replace("= todo", "= \"open\""));
        }

        return [.. migrations];
    }

    private static bool IsUnchanged(string schema, string[] migrations) =>
        !Plan(schema, migrations).Text.Contains("entity", StringComparison.Ordinal);

    private static MigrationPlan Plan(string schema, string[] migrations)
    {
        var state =
            migrations.Length == 0
                ? SchemaState.Empty
                : MigrationReplay
                    .Run(
                        [
                            .. migrations.Select(
                                (x, i) => MigrationParser.Parse($"migrations/{i + 1:D4}_m.goml", x)
                            ),
                        ],
                        NamingConvention.SnakeCase
                    )
                    .Final;

        var declared = DeclaredSchema.Read(
            [new SchemaSource("schema/app.goql", schema, "snake_case")],
            NamingConvention.SnakeCase
        );

        return MigrationPlanner.Plan(
            state,
            SchemaShape.Of(declared.Modules, NamingConvention.SnakeCase),
            NamingConvention.SnakeCase,
            declared.Extensions
        );
    }

    private static async Task AppliesToBothAsync(string[] texts)
    {
        var directory = Directory(texts);
        var final = directory.InFileOrder.Replay.Final;
        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var report = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            directory,
            allowDestructive: true
        );

        await Assert.That(report.Refusal?.Message).IsNull();
        await using var created = await CreatedAsync(final);

        await Assert
            .That(await DifferenceAsync(created, final, postgres.ConnectionString))
            .IsEqualTo(string.Empty);

        await sqlite.AppliesAsync(texts);
        await Assert.That(await sqlite.DifferenceAsync(texts)).IsEqualTo(string.Empty);
    }
}
