using Goodb.SourceGeneration.Completions;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>What an editor says of the functions that are written in GoodbQL (103).</summary>
public sealed class WrittenFunctionNameTests
{
    private const string Pricing = """
        module pricing

        // What is paid.
        function net(total: Decimal, discount: Decimal?) {
          let off = discount ?? 0
          total - off
        }

        function kept(value: Decimal?) { value }
        """;

    private const string Units = """
        module app

        entity Order {
          id: Int @primary
          total: Decimal
        }

        function half(value: Decimal) { pricing.net(value, 1) / 2 }

        query halves() {
          from o in Order
          where half(o.total) > 1
          select { o.id; half = half(o.total); net = pricing.net(o.total, 1) }
        }
        """;

    [Test]
    public async Task The_fixture_has_no_problem()
    {
        var (_, project, _) = Check();

        await Assert
            .That(
                string.Join(
                    "\n",
                    project.Diagnostics.Select(x =>
                        x.Descriptor.Id + " " + x.Message + " " + x.Location
                    )
                )
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("net(total", "Decimal")]
    [Arguments("kept(value", "Decimal?")]
    [Arguments("off =", "Decimal")]
    [Arguments("off\n}", "Decimal")]
    [Arguments("discount ??", "Decimal?")]
    public async Task Hover_shows_the_type_that_the_build_finds(string marker, string type)
    {
        await Assert.That(HoverOn("pricing.goql", marker).Type).IsEqualTo(type);
    }

    [Test]
    public async Task Hover_on_a_call_shows_the_function_its_comment_and_its_type()
    {
        var hover = HoverOn("units.goql", "net(o.total");

        await Assert
            .That(hover.Declaration!)
            .StartsWith("function net(total: Decimal, discount: Decimal?)");

        await Assert.That(hover.Comment).IsEqualTo("What is paid.");
        await Assert.That(hover.Type).IsEqualTo("Decimal");
    }

    [Test]
    [Arguments("units.goql", "net(o.total", "net(total")]
    [Arguments("pricing.goql", "off\n}", "off =")]
    [Arguments("pricing.goql", "discount ??", "discount: Decimal?")]
    public async Task A_name_leads_to_its_declaration(string file, string marker, string declared)
    {
        var (files, _, names) = Check();

        var declaration = NameAt(files, names, file, marker).Declaration;

        await Assert.That(declaration).IsNotNull();
        await Assert.That(declaration!.FilePath).IsEqualTo("/sample/pricing.goql");

        await Assert
            .That(declaration.TextSpan.Start)
            .IsEqualTo(Pricing.IndexOf(declared, StringComparison.Ordinal));
    }

    [Test]
    [Arguments("pricing.goql", "net(total", 3)]
    [Arguments("units.goql", "half(value", 3)]
    [Arguments("pricing.goql", "off =", 2)]
    [Arguments("pricing.goql", "total: Decimal", 2)]
    public async Task The_uses_of_a_name_are_found_in_every_body_and_unit(
        string file,
        string marker,
        int count
    )
    {
        var (files, _, names) = Check();

        var found = NameReferences.Find(
            names,
            files.Select(x => x.Path),
            NameAt(files, names, file, marker),
            withDeclarations: true
        );

        await Assert.That(found.Count).IsEqualTo(count);
    }

    [Test]
    [Arguments("function f(price: Int, rate: Int) { let base = price; |")]
    [Arguments("function f(price: Int, rate: Int) { let base = price\n  base + |")]
    [Arguments("function f(price: Int, rate: Int) { let base = price\n  base + | }")]
    [Arguments("function f(price: Int, rate: Int) { let base = price\n  let more = |\n  base }")]
    public async Task A_body_that_is_being_written_offers_its_parameters_and_lets(string body)
    {
        var labels = Asked.Labels($"module app\n{body}\nentity E {{ id: Int @primary }}", Pricing);

        await Assert.That(labels).Contains("price");
        await Assert.That(labels).Contains("rate");
        await Assert.That(labels).Contains("base");
        await Assert.That(labels).Contains("pricing.net");
        await Assert.That(labels).DoesNotContain("from");
        await Assert.That(labels).DoesNotContain("count");
    }

    [Test]
    public async Task A_let_is_offered_where_a_line_of_a_body_begins()
    {
        await Assert
            .That(Asked.Labels("module app\nfunction f(price: Int) {\n  |\n}"))
            .Contains("let");
    }

    [Test]
    public async Task A_function_is_offered_with_the_type_that_it_is_found_to_have()
    {
        var item = Asked
            .At("module app\nquery q(price: Decimal) { select | }", Pricing)
            .Items.Single(x => x.Label == "pricing.net");

        await Assert
            .That(item.Detail)
            .IsEqualTo("net(total: Decimal, discount: Decimal?): Decimal");
    }

    [Test]
    public async Task A_function_is_offered_after_its_module()
    {
        var labels = Asked.Labels(
            "module app\nquery q(price: Decimal) { select pricing.| }",
            Pricing
        );

        await Assert.That(labels).Contains("net");
    }

    [Test]
    [Arguments("price: Decimal @default(|)")]
    [Arguments("price: Decimal @default(pricing.|)")]
    [Arguments("price: Decimal; rules { index(|) }")]
    [Arguments("price: Decimal; rules { index(pricing.|) }")]
    public async Task What_the_database_keeps_is_offered_none(string member)
    {
        var labels = Asked.Labels(
            $"module app\nentity E {{ id: Int @primary; {member} }}",
            Pricing
        );

        await Assert.That(labels.Where(x => x.EndsWith("net", StringComparison.Ordinal))).IsEmpty();
    }

    private static Hover HoverOn(string file, string marker)
    {
        var (files, project, names) = Check();

        return Hovering.Of(
                project,
                names,
                NameAt(files, names, file, marker),
                x => files.First(f => f.Path == x).Text,
                NamingConvention.SnakeCase
            ) ?? throw new InvalidOperationException($"Nothing at {marker}");
    }

    private static Name NameAt(List<ProjectFile> files, NameIndex names, string file, string marker)
    {
        var asked = files.Single(x => x.Path.EndsWith("/" + file, StringComparison.Ordinal));

        return names.At(asked.Path, asked.Text.IndexOf(marker, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No name at {marker}");
    }

    private static (List<ProjectFile> Files, CheckedProject Project, NameIndex Names) Check()
    {
        List<ProjectFile> files =
        [
            new("/sample/pricing.goql", Pricing),
            new("/sample/units.goql", Units),
        ];

        var names = new NameIndex();

        return (files, ProjectCheck.Run(files, RepositoryProjects.Settings, names), names);
    }
}
