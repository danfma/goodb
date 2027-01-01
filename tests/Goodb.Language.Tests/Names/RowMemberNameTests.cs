using Goodb.SourceGeneration.Completions;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>What an editor says of the members that an extension computes of a row (106).</summary>
public sealed class RowMemberNameTests
{
    private const string Extensions = """
        module shop

        extension Named { full_name { this.first + this.last } }

        extension Order {
          // What is left to pay.
          net: Decimal { this.total - 1 }
          net_again { this.net }
        }

        """;

    private const string Units = """
        module shop

        trait Named { first: String; last: String }
        entity Client extending Named { id: Int @primary }

        entity Order {
          id: Int @primary
          total: Decimal
          client: Client
          lines: Bag<Line>
        }

        entity Line { id: Int @primary; order: Order }
        view Dear { from o in Order where o.total > 1 select { o.id } }

        query listed() {
          from o in Order
          where o.net > 1
          select { o.id; o.net; o.client.full_name }
        }

        query shaped() { from o in Order select o { id; net; client: { full_name } } }

        """;

    [Test]
    public async Task The_fixture_has_no_problem()
    {
        var (_, project, _) = Check();

        await Assert
            .That(
                string.Join("\n", project.Diagnostics.Select(x => $"{x.Descriptor.Id} {x.Message}"))
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    [Arguments("units.goql", "net > 1", "net: Decimal", 5)]
    [Arguments("units.goql", "net; o.client", "net: Decimal", 5)]
    [Arguments("units.goql", "net; client", "net: Decimal", 5)]
    [Arguments("extensions.goql", "net }", "net: Decimal", 5)]
    [Arguments("units.goql", "full_name }\n}", "full_name {", 3)]
    [Arguments("units.goql", "full_name } }", "full_name {", 3)]
    public async Task A_name_leads_to_its_declaration_and_to_every_use(
        string file,
        string marker,
        string declared,
        int places
    )
    {
        var (files, _, names) = Check();
        var name = NameAt(files, names, file, marker);

        await Assert.That(name.Kind).IsEqualTo(NameKind.ComputedMember);

        await Assert
            .That(name.Declaration!.TextSpan.Start)
            .IsEqualTo(Extensions.IndexOf(declared, StringComparison.Ordinal));

        var found = NameReferences.Find(
            names,
            files.Select(x => x.Path),
            name,
            withDeclarations: true
        );

        await Assert.That(found.Count).IsEqualTo(places);
    }

    [Test]
    public async Task Hover_shows_the_body_the_type_and_the_comment()
    {
        var (files, project, names) = Check();

        var hover = Hovering.Of(
            project,
            names,
            NameAt(files, names, "units.goql", "net > 1"),
            x => files.First(f => f.Path == x).Text,
            NamingConvention.SnakeCase
        )!;

        await Assert.That(hover.Declaration!).Contains("net: Decimal { this.total - 1 }");
        await Assert.That(hover.Comment).IsEqualTo("What is left to pay.");
        await Assert.That(hover.Type).IsEqualTo("Decimal");
    }

    [Test]
    [Arguments("query q() { from o in Order where o.| select { o.id } }", "net")]
    [Arguments("query q() { from o in Order where o.client.| select { o.id } }", "full_name")]
    [Arguments("query q() { from o in Order select { o.id; o.| } }", "net")]
    [Arguments("query q() { from o in Order select o { id; | } }", "net")]
    [Arguments("query q() { from o in Order select o { id; client: { | } } }", "full_name")]
    [Arguments("extension Order { more { this.| } }", "net")]
    [Arguments("extension Client { more { this.| } }", "full_name")]
    [Arguments("extension Named { more { this.| } }", "full_name")]
    public async Task It_is_offered_with_the_members_of_the_row(string text, string member)
    {
        var item = Asked.At(Units + text, Extensions).Items.Single(x => x.Label == member);

        await Assert.That(item.Detail).EndsWith("(computed)");
    }

    [Test]
    [Arguments("mutation m() { update Order o set { o.| } }")]
    [Arguments("mutation m(id: Int) { update Order o set { o.total = 1 } returning one { o.| } }")]
    public async Task It_is_not_offered_where_none_is_taken(string text)
    {
        await Assert.That(Asked.Labels(Units + text, Extensions)).DoesNotContain("net");
    }

    [Test]
    public async Task The_entities_the_traits_and_the_views_are_offered_after_the_word()
    {
        var labels = Asked.Labels(Units + "extension |");

        await Assert.That(labels).Contains("Order");
        await Assert.That(labels).Contains("Named");
        await Assert.That(labels).Contains("Dear");
    }

    private static Name NameAt(List<ProjectFile> files, NameIndex names, string file, string marker)
    {
        var asked = files.Single(x => x.Path.EndsWith("/" + file, StringComparison.Ordinal));

        return names.At(asked.Path, asked.Text.IndexOf(marker, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No name at {marker}");
    }

    private static (List<ProjectFile> Files, CheckedProject Project, NameIndex Names) Check()
    {
        var files = new List<ProjectFile>
        {
            new("/sample/extensions.goql", Extensions),
            new("/sample/units.goql", Units),
        };

        var names = new NameIndex();

        return (files, ProjectCheck.Run(files, RepositoryProjects.Settings, names), names);
    }
}
