using Goodb.SourceGeneration.Completions;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Hovers;
using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>What an editor says of the members that an extension computes of a value (106).</summary>
public sealed class ComputedMemberNameTests
{
    private const string Calendar = """
        module calendar

        extension Date {
          // The quarter of the year.
          quarter: Int { (this.month + 2) / 3 }
          half_year { this.quarter > 2 ? 2 : 1 }
          next {
            let found = this
            found.quarter + 1
          }
        }

        """;

    private const string Units = """
        module app

        scalar Email extending String

        extension Email { is_ours { this like "%@ours.org" } }

        entity Order {
          id: Int @primary
          day: Date
          due: Date?
          mail: Email
        }

        query orders(asked: Date) {
          from o in Order
          where o.day.quarter == asked.half_year
          select { o.id; q = o.due?.quarter; o.mail.is_ours }
        }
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
    [Arguments("units.goql", "quarter == asked", "quarter: Int {")]
    [Arguments("units.goql", "quarter; o.mail", "quarter: Int {")]
    [Arguments("units.goql", "half_year\n", "half_year {")]
    [Arguments("calendar.goql", "quarter > 2", "quarter: Int {")]
    [Arguments("calendar.goql", "quarter + 1", "quarter: Int {")]
    public async Task A_name_leads_to_its_declaration(string file, string marker, string declared)
    {
        var (files, _, names) = Check();
        var name = NameAt(files, names, file, marker);

        await Assert.That(name.Kind).IsEqualTo(NameKind.ComputedMember);
        await Assert.That(name.Declaration!.FilePath).IsEqualTo("/sample/calendar.goql");

        await Assert
            .That(name.Declaration.TextSpan.Start)
            .IsEqualTo(Calendar.IndexOf(declared, StringComparison.Ordinal));
    }

    // Each is named alone, beside another member, and of a 'unique', which the parser reads as a constraint.
    [Test]
    [Arguments("index(net)")]
    [Arguments("index(id, net desc)")]
    [Arguments("unique(id, net)")]
    [Arguments("postgres::index(net)")]
    public async Task An_index_leads_to_the_member_that_it_is_over(string rule)
    {
        var text =
            $"module shop\nentity Sale {{ id: Int @primary; total: Int; rules {{ {rule} }} }}\n"
            + "extension Sale { net { this.total - 1 } }\n";

        var names = new NameIndex();

        ProjectCheck.Run(
            [new ProjectFile("/sample/shop.goql", text)],
            RepositoryProjects.Settings,
            names
        );

        var at = text.IndexOf("net", StringComparison.Ordinal);
        var name = names.At("/sample/shop.goql", at)!;

        await Assert.That(name.Kind).IsEqualTo(NameKind.ComputedMember);

        await Assert
            .That(name.Declaration!.TextSpan.Start)
            .IsEqualTo(text.IndexOf("net {", StringComparison.Ordinal));
    }

    [Test]
    public async Task Hover_shows_the_body_and_the_comment()
    {
        var hover = HoverOn("units.goql", "quarter == asked");

        await Assert.That(hover.Declaration!).Contains("quarter: Int { (this.month + 2) / 3 }");
        await Assert.That(hover.Comment).IsEqualTo("The quarter of the year.");
        await Assert.That(hover.Type).IsEqualTo("Int");
    }

    // The unit is planned three times: 'squared' is known after the first, and 'sized' after the second.
    [Test]
    public async Task Names_of_a_unit_that_is_planned_again_are_those_of_its_last_plan()
    {
        const string text = """
            module app

            function size(value: Int): Int = "abs"
            extension Int { squared { this * this } sized { size(this) } }
            entity Order { id: Int @primary }

            query q() {
              let rows = (from o in Order let n = count(from x in Order where x.id < o.id) select { o.id; m = n.squared.sized })
              from e in (rows also rows)
              select e
            }
            """;

        List<ProjectFile> files = [new("/sample/units.goql", text)];
        var names = new NameIndex();
        var project = ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        await Assert.That(project.Diagnostics).IsEmpty();

        foreach (
            var (read, declared) in new[] { ("squared.", "squared {"), ("sized })", "sized {") }
        )
        {
            var name = NameAt(files, names, "units.goql", read);

            await Assert.That(name.Kind).IsEqualTo(NameKind.ComputedMember);

            await Assert
                .That(name.Declaration!.TextSpan.Start)
                .IsEqualTo(text.IndexOf(declared, StringComparison.Ordinal));
        }

        await Assert
            .That(NameAt(files, names, "units.goql", "n.squared").Kind)
            .IsEqualTo(NameKind.Let);
    }

    [Test]
    public async Task Every_place_that_names_it_is_found()
    {
        var (files, _, names) = Check();

        var found = NameReferences.Find(
            names,
            files.Select(x => x.Path),
            NameAt(files, names, "calendar.goql", "quarter: Int"),
            withDeclarations: true
        );

        await Assert.That(found.Count).IsEqualTo(5);
    }

    [Test]
    [Arguments("query q() { from o in Order where o.day.| select { o.id } }")]
    [Arguments("query q(day: Date) { select day.| }")]
    public async Task It_is_offered_after_a_value(string query)
    {
        var item = Asked.At(Units + "\n" + query, Calendar).Items.Single(x => x.Label == "quarter");

        await Assert.That(item.Detail).IsEqualTo("Int (computed)");
    }

    [Test]
    public async Task The_members_of_a_scalar_are_offered_after_one_alone()
    {
        const string schema = """
            module app
            scalar Email extending String
            extension Email { is_ours { this like "%@ours.org" } }
            entity Order { id: Int @primary; mail: Email; name: String }

            """;

        await Assert
            .That(
                Asked.Labels(
                    schema + "query q() { from o in Order where o.mail.| select { o.id } }"
                )
            )
            .Contains("is_ours");

        await Assert
            .That(
                Asked.Labels(
                    schema + "query q() { from o in Order where o.name.| select { o.id } }"
                )
            )
            .DoesNotContain("is_ours");
    }

    [Test]
    public async Task A_body_is_offered_this_and_what_it_has()
    {
        await Assert
            .That(Asked.Labels("module app\nextension Date { after { | } }"))
            .Contains("this");

        var labels = Asked.Labels("module app\nextension Date { after { this.| } }", Calendar);

        await Assert.That(labels).Contains("month");
        await Assert.That(labels).Contains("quarter");
    }

    [Test]
    public async Task It_is_offered_as_no_function()
    {
        var labels = Asked.Labels("module app\nquery q(day: Date) { select | }", Calendar);

        await Assert
            .That(labels.Where(x => x.Contains("quarter", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task The_types_are_offered_after_the_word()
    {
        var labels = Asked.Labels("module app\nscalar Email extending String\nextension |");

        await Assert.That(labels).Contains("Date");
        await Assert.That(labels).Contains("Email");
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
            new("/sample/calendar.goql", Calendar),
            new("/sample/units.goql", Units),
        ];

        var names = new NameIndex();

        return (files, ProjectCheck.Run(files, RepositoryProjects.Settings, names), names);
    }
}
