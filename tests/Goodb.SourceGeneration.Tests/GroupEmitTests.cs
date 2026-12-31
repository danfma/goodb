using System.IO;
using Goodb.SourceGeneration.Tests.DocumentationExamples;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using VerifyTUnit;

namespace Goodb.SourceGeneration.Tests;

// Feature 022: what the generator emits for units of a `group`, and that a caller can compile against it.
public sealed class GroupEmitTests
{
    private const string GuideOfGroups = "docs/guides/advanced-units.md";

    private const string Schema = """
        module shop

        entity Product {
          id: Int @primary
          name: String
        }

        group products {
          query by_id(id: Int) {
            from p in Product
            where p.id == id
            select p
          }

          query search(name: optional String) {
            from p in Product
            where p.name == name when name
            select p
          }

          mutation rename(id: Int, name: String) {
            update Product p
            where p.id == id
            set { p.name = name }
          }
        }

        query all_named(name: String) {
          from p in Product
          where p.name == name
          select p
        }
        """;

    private const string MoreProducts = """
        module shop

        group products {
          query titles(id: Int) {
            from p in Product
            where p.id == id
            select { title = p.name }
          }
        }

        group product {
          query titles(id: Int) {
            from p in Product
            where p.id == id
            select { title = p.name }
          }
        }
        """;

    [Test]
    public Task Grouped_units_snapshot()
    {
        var driver = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", Schema))
            .RunGenerators(CSharpCompilation.Create("Tests"));

        return Verifier.Verify(driver);
    }

    [Test]
    public async Task A_group_of_two_files_is_called_as_one()
    {
        const string userCode = """
            using System.Threading.Tasks;
            using Goodb.Abstractions.Sessions;
            using Schema.Shop;

            public static class Caller
            {
                public static async Task Call(ISession session)
                {
                    ProductsGroup products = session.Products;
                    ISession same = products.Session;
                    int renamed = await products.Rename(1, "a");
                    foreach (Product x in await products.ById(1)) { }
                    foreach (Product x in await products.Search()) { }
                    foreach (ProductsTitlesResult x in await products.Titles(1)) { }
                    foreach (ProductTitlesResult x in await session.Product.Titles(1)) { }
                    foreach (Product x in await session.AllNamed("a")) { }
                    await session.Products.Twice();
                }

                extension(ProductsGroup products)
                {
                    public async ValueTask Twice()
                    {
                        await products.Rename(1, "a");
                        await products.Rename(1, "b");
                    }
                }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors([Schema, MoreProducts], userCode);

        await Assert.That(errors).IsEmpty();
    }

    // In the struct, the method `Product` and the entity `Product` share a name.
    [Test]
    public async Task A_unit_named_like_an_entity_compiles()
    {
        const string goql = """
            module shop

            entity Product {
              id: Int @primary
            }

            group products {
              query product(id: Int) {
                from p in Product
                where p.id == id
                select p
              }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(goql, string.Empty);

        await Assert.That(errors).IsEmpty();
    }

    // The limit of the design: the generator cannot know which namespaces a file imports.
    [Test]
    public async Task One_group_name_in_two_modules_is_ambiguous_only_when_both_are_imported()
    {
        const string catalog = """
            module catalog

            entity Item {
              id: Int @primary
            }

            group products {
              query by_id(id: Int) {
                from i in Item
                where i.id == id
                select i
              }
            }
            """;

        var sales = catalog.Replace("module catalog", "module sales").Replace("Item", "Line");

        const string bothImported = """
            using Goodb.Abstractions.Sessions;
            using Schema.Catalog;
            using Schema.Sales;

            public static class Caller
            {
                public static void Call(ISession session) => _ = session.Products;
            }
            """;

        const string aliased = """
            using Goodb.Abstractions.Sessions;
            using CatalogProducts = Schema.Catalog.ProductsGroup;
            using Schema.Sales;

            public static class Caller
            {
                public static void Call(ISession session)
                {
                    _ = session.Products.ById(1);
                    _ = new CatalogProducts(session).ById(1);
                }
            }
            """;

        var ambiguous = GeneratedCodeCompilation.Errors([catalog, sales], bothImported);
        var errors = GeneratedCodeCompilation.Errors([catalog, sales], aliased);

        await Assert.That(ambiguous.Select(x => x.Id)).Contains("CS9286");
        await Assert.That(errors).IsEmpty();
    }

    // What the guide of the groups shows for it, in a file that imports both (#240).
    [Test]
    public async Task The_form_of_the_guide_for_one_group_name_in_two_modules_compiles()
    {
        const string catalog = """
            module catalog

            entity Item {
              id: Int @primary
            }

            group products {
              query by_id(id: Int) {
                from i in Item
                where i.id == id
                select i
              }
            }
            """;

        var sales = catalog.Replace("module catalog", "module sales").Replace("Item", "Line");

        var shown = MarkdownBlockScanner
            .Scan(File.ReadAllText(Path.Combine(RepositoryRoot.Folder, GuideOfGroups)))
            .OfType<CodeFenceBlock>()
            .Single(x => x.Content.Contains("using CatalogProducts", StringComparison.Ordinal))
            .Content.Split('\n');

        var aliases = shown.Where(x => x.StartsWith("using ", StringComparison.Ordinal));
        var statements = shown.Where(x => !x.StartsWith("using ", StringComparison.Ordinal));

        var userCode = $$"""
            using Goodb.Abstractions.Sessions;
            using MyApp.Schema.Catalog;
            using MyApp.Schema.Sales;
            {{string.Join('\n', aliases)}}

            public static class Caller
            {
                public static void Call(ISession session)
                {
                    {{string.Join('\n', statements)}}
                    _ = catalogProducts.ById(1);
                    _ = salesProducts.ById(1);
                }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(
            [
                new TestAdditionalText("schema/catalog.goql", catalog),
                new TestAdditionalText("schema/sales.goql", sales),
            ],
            userCode,
            new Dictionary<string, string> { ["build_property.RootNamespace"] = "MyApp" }
        );

        await Assert.That(errors).IsEmpty();
    }

    [Test]
    public async Task Units_of_a_group_are_not_members_of_the_session()
    {
        const string userCode = """
            using Goodb.Abstractions.Sessions;
            using Schema.Shop;

            public static class Caller
            {
                public static void Call(ISession session) => session.Rename(1, "a");
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(Schema, userCode);

        await Assert.That(errors.Select(x => x.Id)).Contains("CS1061");
    }
}
