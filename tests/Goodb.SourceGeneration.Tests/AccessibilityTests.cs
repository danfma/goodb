using System.IO;
using Goodb.Providers.ConformanceTests;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 060: the generated types as the project wants them to be seen.
public sealed class AccessibilityTests
{
    private const string Property = "build_property.GoodbAccessibility";

    private const string Schema = """
        module shop;

        session tenant: Int;

        entity Writer {
          id: Int @primary;
          name: String;
          places: List<Place>(table: "writer_places");
        }

        record Place {
          town: String;
        }

        entity Book {
          shelf: Int;
          number: Int;
          tenant_id: Int;
          title: String;
          writer: Writer;

          rules {
            postgres::policy(tenant_id == session::tenant);
            primary(shelf, number);
          }
        }

        query books() {
          from x in Book
          select x { title, writer: { name } }
        }

        query cards() {
          from x in Book
          select x { title } into Shop.BookCard
        }

        query titles() {
          from x in Book
          select { x.title, x.shelf }
        }

        mutation add_writer(id: Int, name: String) {
          insert Writer w {
            w.id = id
            w.name = name
          }
          returning { w.id, w.name }
        }

        record NewWriter {
          id: Int;
          name: String;
        }

        mutation add_writers(writers: List<NewWriter>) {
          insert Writer w from row in writers {
            w.id = row.id
            w.name = row.name
          }
          returning { w.id, w.name }
        }

        group by_writer {
          query count_of(id: Int) {
            from x in Book
            where x.shelf == id
            select x
          }

          mutation remove(id: Int) {
            delete Book x
            where x.shelf == id
          }
        }
        """;

    // What a user writes beside the generated types.
    private const string Application = """
        namespace Shop
        {
            internal sealed record BookCard(string Title);
        }

        namespace Schema.Shop
        {
            internal partial class Writer;

            partial class Book;

            partial record Place;
        }
        """;

    [Test]
    public async Task Internal_leaves_no_public_type_and_compiles()
    {
        var files = SchemaFiles();

        var result = Run("internal", files);
        var generated = result.GeneratedTrees;
        var errors = GeneratedCodeCompilation.Errors(files, Application, Properties("internal"));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(string.Join('\n', PublicTypesOf(generated))).IsEqualTo("");
        await Assert.That(TypesOf(generated)).Count().IsGreaterThan(8);
        await Assert.That(string.Join('\n', errors)).IsEqualTo("");
    }

    [Test]
    [Arguments("")]
    [Arguments("public")]
    [Arguments(" Public ")]
    public async Task Public_writes_what_an_unset_property_writes(string value)
    {
        var unset = Sources(Run(null, SchemaFiles()));

        var said = Sources(Run(value, SchemaFiles()));

        await Assert.That(said).IsEqualTo(unset);
        await Assert.That(said).Contains("public partial class Writer");
    }

    [Test]
    public async Task A_part_of_the_user_with_another_accessibility_is_an_error_of_csharp()
    {
        const string other = """
            namespace Shop
            {
                internal sealed record BookCard(string Title);
            }

            namespace Schema.Shop
            {
                public partial class Writer;
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(SchemaFiles(), other, Properties("internal"));

        await Assert.That(errors.Select(x => x.Id)).Contains("CS0262");
    }

    /// <summary>
    /// A type of the user that 'into' or '@csharp' names is seen at least as far as what is generated of it. Only an
    /// 'internal' one in a project of public types is not, which C# says where the generated type shows it. A separate
    /// converter class is called only inside generated method bodies, so it may be 'internal' under either accessibility.
    /// </summary>
    [Test]
    [Arguments("public", "public", "public", "public", "")]
    [Arguments("public", "public", "public", "internal", "")]
    [Arguments("internal", "public", "public", "public", "")]
    [Arguments("internal", "internal", "internal", "internal", "")]
    [Arguments("public", "internal", "public", "public", "CS0050")]
    [Arguments("public", "public", "internal", "internal", "CS0050,CS0051,CS0053")]
    public async Task A_type_of_the_user_is_seen_as_far_as_the_generated_ones(
        string generated,
        string record,
        string value,
        string converter,
        string expected
    )
    {
        const string schema = """
            module shop;

            scalar Label extending String @csharp("Domain.Label", converter: "Domain.LabelConverter");

            session active_label: Label;

            entity Shelf {
              id: Int @primary;
              label: Label;
            }

            query cards() {
              from x in Shelf
              select x { id } into Domain.ShelfCard
            }

            query labelled(label: Label, labels: List<Label>) {
              from x in Shelf
              where x.label == label || x.label in labels
              select x
            }

            mutation add_shelf(id: Int, label: Label) {
              insert Shelf s { s.id = id s.label = label }
              returning s.label
            }
            """;

        var application = $$"""
            namespace Domain
            {
                {{record}} sealed record ShelfCard(int Id);

                {{value}} readonly record struct Label(string Text);

                {{converter}} sealed class LabelConverter
                    : Goodb.Abstractions.Mapping.IDatabaseConverter<Label, string>
                {
                    public static string ToDatabase(Label value) => value.Text;

                    public static Label FromDatabase(string value) => new(value);
                }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors(
            [new TestAdditionalText("schema/app.goql", schema)],
            application,
            Properties(generated)
        );

        var said = string.Join(',', errors.Select(x => x.Id).Distinct().Order());

        await Assert.That(said).IsEqualTo(expected).Because(string.Join('\n', errors));
    }

    [Test]
    public async Task Another_value_is_refused_with_the_two_there_are()
    {
        var diagnostics = Run("friend", SchemaFiles()).Diagnostics;

        var said = string.Join(
            '\n',
            diagnostics.Select(x =>
                $"{x.Id} {x.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
            )
        );

        await Assert.That(said).StartsWith("ORM495 ");
        await Assert.That(said).Contains("public");
        await Assert.That(said).Contains("internal");
        await Assert.That(diagnostics.Length).IsEqualTo(1);
    }

    /// <summary>Whatever a schema of the repository declares, none of it is public.</summary>
    [Test]
    public async Task No_project_of_the_repository_has_a_public_type_when_internal()
    {
        var found = new List<string>();
        var types = 0;

        foreach (var project in RepositorySchemas.Projects)
        {
            var files = RepositorySchemas
                .FilesOf(project)
                .Select(x => new TestAdditionalText(
                    x,
                    File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))
                ))
                .ToArray<AdditionalText>();

            var generated = Run("internal", files).GeneratedTrees;
            found.AddRange(PublicTypesOf(generated).Select(x => $"{project}: {x}"));
            types += TypesOf(generated).Count();
        }

        await Assert.That(string.Join('\n', found)).IsEqualTo("");
        await Assert.That(types).IsGreaterThan(100);
    }

    private static AdditionalText[] SchemaFiles() =>
        [new TestAdditionalText("schema/app.goql", Schema)];

    private static Dictionary<string, string> Properties(string value) =>
        new() { [Property] = value };

    private static GeneratorDriverRunResult Run(string? value, AdditionalText[] files) =>
        GeneratorTestHarness
            .CreateUntrackedDriver(value is null ? [] : Properties(value), files)
            .RunGenerators(CSharpCompilation.Create("Accessibility"))
            .GetRunResult();

    private static string Sources(GeneratorDriverRunResult result) =>
        string.Join('\n', result.GeneratedTrees.Select(x => x.FilePath + "\n" + x.GetText()));

    private static IEnumerable<MemberDeclarationSyntax> TypesOf(IEnumerable<SyntaxTree> trees) =>
        trees.SelectMany(x =>
            x.GetRoot()
                .DescendantNodes()
                .OfType<MemberDeclarationSyntax>()
                .Where(y => y is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
        );

    private static IEnumerable<string> PublicTypesOf(IEnumerable<SyntaxTree> trees) =>
        TypesOf(trees)
            .Where(x => x.Modifiers.Any(SyntaxKind.PublicKeyword))
            .Select(x => x.ToString().Split('\n')[0]);
}
