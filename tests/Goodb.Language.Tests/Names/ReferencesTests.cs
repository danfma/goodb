using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

/// <summary>Where one thing is named, over the files of a project (039).</summary>
public sealed class ReferencesTests
{
    private const string Platform = """
        module platform

        scalar Code extending String

        alias Label = String

        entity Operator {
          id: Int @primary
          name: Label
        }

        function slug(value: String): String = "lower"
        """;

    private const string App = """
        module app

        session tenant: Int

        trait Owned {
          owner_name: String @max_length(10)
        }

        entity Menu extending Owned {
          id: Int @primary
          number: Int @default(session.tenant)
          code: platform.Code
          operator: platform.Operator
          dishes: List<Dish>(order: price, owner: menu)

          rules {
            unique(owner_name, number)
          }
        }

        entity Dish extending Owned {
          id: Int @primary
          price: Int
          menu: Menu
        }
        """;

    private const string Units = """
        module app

        query menus(wanted: String) {
          from m in Menu
          let who = m.operator.name
          where m.owner_name == wanted && who == platform.slug(wanted) && m.number == session.tenant
          select m { owner_name; dishes: { owner_name; price } }
        }

        mutation rename(id: Int, name: String) {
          update Dish d
          where d.id == id
          set { d.owner_name = name }
        }
        """;

    [Test]
    public async Task The_fixture_has_no_problem()
    {
        var (project, _) = Check();

        await Assert
            .That(string.Join("\n", project.Diagnostics.Select(x => x.ToString())))
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_member_of_a_trait_has_the_uses_of_every_entity_that_takes_it()
    {
        await Assert
            .That(Asked("app.goql", "owner_name: String"))
            .IsEqualTo(
                """
                app.goql: [owner_name]: String @max_length(10)
                app.goql: unique([owner_name], number)
                units.goql: where m.[owner_name] == wanted && who == platform.slug(wanted) && m.number == session.tenant
                units.goql: select m { [owner_name]; dishes: { owner_name; price } }
                units.goql: select m { owner_name; dishes: { [owner_name]; price } }
                units.goql: set { d.[owner_name] = name }
                """
            );
    }

    [Test]
    public async Task The_declaration_may_be_left_out()
    {
        await Assert
            .That(Asked("units.goql", "price }", withDeclarations: false))
            .IsEqualTo(
                """
                app.goql: dishes: List<Dish>(order: [price], owner: menu)
                units.goql: select m { owner_name; dishes: { owner_name; [price] } }
                """
            );
    }

    [Test]
    public async Task A_module_has_its_declarations_and_every_name_in_front_of_a_dot()
    {
        await Assert
            .That(Asked("app.goql", "platform.Code"))
            .IsEqualTo(
                """
                app.goql: code: [platform].Code
                app.goql: operator: [platform].Operator
                platform.goql: module [platform]
                units.goql: where m.owner_name == wanted && who == [platform].slug(wanted) && m.number == session.tenant
                """
            );

        await Assert
            .That(Asked("app.goql", "app\n", withDeclarations: false))
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_session_value_is_declared_once_and_used_where_it_is_read()
    {
        await Assert
            .That(Asked("units.goql", "tenant\n"))
            .IsEqualTo(
                """
                app.goql: session [tenant]: Int
                app.goql: number: Int @default(session.[tenant])
                units.goql: where m.owner_name == wanted && who == platform.slug(wanted) && m.number == session.[tenant]
                """
            );
    }

    // 123: the value is that of the module that is written, and one of the same name of another is not it.
    [Test]
    public async Task A_session_value_of_another_module_is_used_where_its_module_is_written()
    {
        var files = new List<ProjectFile>
        {
            new("/sample/common.goql", "module common\nsession tenant: Int\n"),
            new(
                "/sample/orders.goql",
                "module orders\nsession tenant: Int\n"
                    + "entity Order { id: Int @primary; a: Int @default(common.session.tenant)\n"
                    + "  b: Int @default(session.tenant); }\n"
            ),
        };

        var names = new NameIndex();
        ProjectCheck.Run(files, RepositoryProjects.Settings, names);

        var declared = files[0].Text.IndexOf("tenant", StringComparison.Ordinal);
        var name = names.At(files[0].Path, declared)!;

        var found = NameReferences
            .Find(names, files.Select(x => x.Path), name, withDeclarations: true)
            .Select(x => Line(files, x));

        await Assert
            .That(string.Join("\n", found))
            .IsEqualTo(
                """
                common.goql: session [tenant]: Int
                orders.goql: entity Order { id: Int @primary; a: Int @default(common.session.[tenant])
                """
            );
    }

    [Test]
    public async Task A_parameter_is_of_its_unit_alone()
    {
        await Assert
            .That(Asked("units.goql", "name: String) {"))
            .IsEqualTo(
                """
                units.goql: mutation rename(id: Int, [name]: String) {
                units.goql: set { d.owner_name = [name] }
                """
            );
    }

    [Test]
    public async Task A_value_is_written_where_it_is_declared_or_assigned_and_read_elsewhere()
    {
        await Assert
            .That(Accesses("units.goql", "owner_name; dishes: {"))
            .IsEqualTo("Text Read Read Read Read Write");

        await Assert.That(Accesses("units.goql", "name: String) {")).IsEqualTo("Write Read");

        // A type is neither.
        await Assert.That(Accesses("app.goql", "Menu extending")).IsEqualTo("Text Text Text");
    }

    [Test]
    public async Task A_word_that_no_file_declares_has_no_references()
    {
        await Assert.That(Asked("app.goql", "Int @primary")).IsEqualTo(string.Empty);
    }

    private static string Accesses(string file, string marker)
    {
        var files = Files();
        var (_, names) = Check();
        var asked = files.Single(x => x.Path.EndsWith("/" + file, StringComparison.Ordinal));
        var name = names.At(asked.Path, asked.Text.IndexOf(marker, StringComparison.Ordinal))!;

        return string.Join(
            " ",
            NameReferences
                .Find(names, files.Select(x => x.Path), name, withDeclarations: true)
                .Select(x => NameAccesses.Of(x, names))
        );
    }

    private static (CheckedProject Project, NameIndex Names) Check()
    {
        var names = new NameIndex();
        var project = ProjectCheck.Run(Files(), RepositoryProjects.Settings, names);

        return (project, names);
    }

    private static List<ProjectFile> Files() =>
        [
            new("/sample/app.goql", App.Replace("\r\n", "\n")),
            new("/sample/platform.goql", Platform.Replace("\r\n", "\n")),
            new("/sample/units.goql", Units.Replace("\r\n", "\n") + "\n"),
        ];

    // Each reference to the name at the start of the marker, as its line with the name in brackets.
    private static string Asked(string file, string marker, bool withDeclarations = true)
    {
        var files = Files();
        var (_, names) = Check();
        var asked = files.Single(x => x.Path.EndsWith("/" + file, StringComparison.Ordinal));
        var name = names.At(asked.Path, asked.Text.IndexOf(marker, StringComparison.Ordinal))!;

        return string.Join(
            "\n",
            NameReferences
                .Find(names, files.Select(x => x.Path), name, withDeclarations)
                .Select(x => Line(files, x))
        );
    }

    private static string Line(List<ProjectFile> files, Name name)
    {
        var path = name.Location.FilePath;
        var text = files.Single(x => x.Path == path).Text;
        var span = name.Location.TextSpan;
        var start = text.LastIndexOf('\n', span.Start) + 1;
        var end = text.IndexOf('\n', span.End);

        var line = text[start..(end < 0 ? text.Length : end)]
            .Insert(span.End - start, "]")
            .Insert(span.Start - start, "[");

        return $"{Path.GetFileName(path)}: {line.Trim()}";
    }
}
