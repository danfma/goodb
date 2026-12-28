using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Translation;
using Goodb.Migrations.Translation.PostgreSql;
using Goodb.Migrations.Translation.Sqlite;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Schema;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// A module without concrete entities (only <c>abstract entity</c>, <c>trait</c>, <c>scalar</c>, <c>alias</c>,
/// <c>function</c>, <c>session</c>, <c>postgres::extension</c>, or queries) creates nothing of its own in the database,
/// so neither <c>create</c> nor the schema outline comparison asks for a <c>create module</c> for it.
/// </summary>
public class ModuleWithoutEntitiesTests
{
    private const string Shop = """
        module shop;

        entity Item {
          id: Int @primary;
        }
        """;

    private const string ExtendingShop = """
        module shop;

        entity Item extending freight_probe.Noted {
          id: Int @primary;
        }
        """;

    private const string FreightProbe = """
        module freight_probe;

        abstract entity Noted {
          note: String?;
        }
        """;

    [Test]
    [Arguments("abstract entity", FreightProbe)]
    [Arguments("trait", "module freight_probe; trait Noted { note: String?; }")]
    [Arguments("scalar", "module freight_probe; scalar Code extending String @max_length(3);")]
    [Arguments("alias", "module freight_probe; alias Code = String;")]
    [Arguments("record", "module freight_probe; record Stop { place: String; }")]
    [Arguments(
        "query",
        "module freight_probe; query items() { from i in shop.Item select i { id } }"
    )]
    [Arguments(
        "query into record",
        "module freight_probe; query items() { from i in shop.Item select i { id } into ItemRow }"
    )]
    [Arguments("function", "module freight_probe; function make_id(): Int = \"make_id\";")]
    [Arguments("session", "module freight_probe; session tenant_id: Uuid;")]
    public async Task A_module_without_concrete_entities_is_not_created_and_matches_the_outline(
        string kind,
        string probe
    )
    {
        var files = new[] { Shop, probe };
        var migration = Schemas.Created([], files);

        await Assert.That(migration).DoesNotContain("freight_probe").Because(kind);
        await Assert.That(migration).Contains("create module shop;").Because(kind);
        await Assert.That(Schemas.Created([migration], files)).IsEmpty().Because(kind);
        await Assert.That(Schemas.Difference([migration], files).IsEmpty).IsTrue().Because(kind);

        await AssertOutlineMatchesAsync(migration, files, kind);
    }

    [Test]
    public async Task An_entity_extending_an_abstract_entity_of_another_module_does_not_create_that_module()
    {
        var files = new[] { ExtendingShop, FreightProbe };
        var migration = Schemas.Created([], files);

        await Assert.That(migration).DoesNotContain("freight_probe");
        await Assert.That(migration).Contains("note: String?;");
        await Assert.That(Schemas.Created([migration], files)).IsEmpty();
        await Assert.That(Schemas.Difference([migration], files).IsEmpty).IsTrue();

        await AssertOutlineMatchesAsync(
            migration,
            files,
            "abstract entity extended by another module"
        );
    }

    [Test]
    public async Task A_project_with_only_an_abstract_entity_module_writes_nothing_and_matches_the_empty_outline()
    {
        var files = new[] { FreightProbe };
        var migration = Schemas.Created([], files);

        await Assert.That(migration).IsEmpty();
        await Assert.That(Schemas.Difference([], files).IsEmpty).IsTrue();

        await AssertOutlineMatchesAsync(migration: null, files, "abstract entity module alone");
    }

    [Test]
    public async Task A_module_with_only_an_extension_writes_the_extension_without_creating_the_module()
    {
        var files = new[]
        {
            Shop,
            "module freight_probe; postgres::extension unaccent @schema(\"public\");",
        };

        var migration = Schemas.Created([], files);

        await Assert.That(migration).DoesNotContain("create module freight_probe;");

        await Assert
            .That(migration)
            .Contains("create postgres::extension unaccent @schema(\"public\");");

        await Assert.That(Schemas.Created([migration], files)).IsEmpty();
        await Assert.That(Schemas.Difference([migration], files).IsEmpty).IsTrue();

        await AssertOutlineMatchesAsync(migration, files, "extension only");
    }

    // Its functions are declared by the migrations, and its session values are not (072).
    [Test]
    public async Task A_module_of_functions_that_a_default_of_another_calls_is_created_and_matches_the_outline()
    {
        var files = new[]
        {
            """
                module shop;

                entity Item {
                  id: Int @primary @default(freight_probe.make_id());
                }
                """,
            """
                module freight_probe;

                session tenant_id: Uuid;
                function make_id(): Int = "make_id";
                """,
        };

        var migration = Schemas.Created([], files);

        await Assert.That(migration).Contains("create module freight_probe;");
        await Assert.That(Schemas.Created([migration], files)).IsEmpty();
        await Assert.That(Schemas.Difference([migration], files).IsEmpty).IsTrue();
        await AssertOutlineMatchesAsync(migration, files, "function called by another module");
    }

    [Test]
    public async Task A_module_with_only_an_external_entity_still_creates_the_module_and_matches_the_outline()
    {
        var files = new[]
        {
            Shop,
            "module freight_probe; external entity ExternalItem { id: Int @primary; }",
        };

        var migration = Schemas.Created([], files);

        await Assert.That(migration).Contains("create module freight_probe;");
        await Assert.That(migration).Contains("external entity ExternalItem");
        await Assert.That(Schemas.Created([migration], files)).IsEmpty();
        await Assert.That(Schemas.Difference([migration], files).IsEmpty).IsTrue();

        await AssertOutlineMatchesAsync(migration, files, "external entity only");
    }

    [Test]
    public async Task Removing_the_last_concrete_entity_while_keeping_an_abstract_entity_matches_the_outline()
    {
        const string initial = """
            module freight_probe;

            abstract entity Noted {
              note: String?;
            }

            entity Probe {
              id: Int @primary;
            }
            """;

        var first = Schemas.Created([], Shop, initial);
        var second = Schemas.Created([first], Shop, FreightProbe);

        await Assert.That(second).Contains("keep entity Probe;");
        await Assert.That(second).DoesNotContain("keep module freight_probe;");
        await Assert.That(Schemas.Created([first, second], Shop, FreightProbe)).IsEmpty();
        await Assert.That(Schemas.Difference([first, second], Shop, FreightProbe).IsEmpty).IsTrue();

        await AssertOutlineMatchesAsync(
            [first, second],
            [Shop, FreightProbe],
            "last concrete entity kept"
        );
    }

    private static Task AssertOutlineMatchesAsync(
        string? migration,
        string[] files,
        string because
    ) => AssertOutlineMatchesAsync(migration is null ? [] : [migration], files, because);

    private static async Task AssertOutlineMatchesAsync(
        string[] migrations,
        string[] files,
        string because
    )
    {
        const NamingConvention Convention = NamingConvention.SnakeCase;

        var project = Schemas.Project(files);
        await Assert.That(project.HasErrors).IsFalse().Because(because);

        var identities = project
            .Modules.SelectMany(module =>
                module.Entities.Select(entity => (module.ModuleName, EntityName: entity.Name))
            )
            .Select((x, i) => new EntityIdentity(x.ModuleName, x.EntityName, i))
            .ToList();

        var extensions = project
            .Extensions.Select(x => new ReplayedExtension(x.Name, x.Schema, KeptSince: null))
            .ToList();

        var meant = new SchemaState(
            SchemaLinker.Link(project.Modules, Convention),
            [],
            [],
            [],
            identities
        )
        {
            Extensions = extensions,
        };

        var replayed = migrations.Length == 0 ? SchemaState.Empty : Schemas.Replayed(migrations);
        var given = replayed with { Columns = [], Entities = [], KeptModules = [] };

        var translations = new IDatabaseTranslation[]
        {
            PostgreSqlTranslation.Instance,
            SqliteTranslation.Instance,
        };

        foreach (var translation in translations)
        {
            var differences = SchemaOutline.Differences(
                SchemaOutline.Of(meant, Convention, translation),
                SchemaOutline.Of(given, Convention, translation)
            );

            await Assert
                .That(differences)
                .IsEmpty()
                .Because(
                    $"{because} ({translation.DialectName}): {string.Join("; ", differences)}"
                );
        }
    }
}
