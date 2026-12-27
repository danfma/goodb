using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Names;

// Feature 049: a name of another file leads to its declaration, with or without its module.
public sealed class ModuleNameIndexTests
{
    private const string Platform = """
        module platform;

        scalar Code extending String;

        entity Operator {
          id: Int @primary;
          name: String;
        }

        function slug(value: String): String = "lower";
        """;

    private const string App = """
        module app;

        entity Menu {
          id: Int @primary;
          operator: platform.Operator;
          spare: Operator;
          code: platform.Code;
          others: Set<platform.Operator>;
        }

        query menus(who: platform.Operator) {
          from o in platform.Operator
          where o.name == platform.slug(o.name)
          select o
        }

        mutation add(id: Int) {
          insert platform.Operator p { p.id = id p.name = "a" }
        }
        """;

    [Test]
    public async Task Each_name_of_another_module_leads_to_its_declaration()
    {
        var names = new NameIndex();

        ProjectCheck.Run(
            [new("/sample/app.goql", App), new("/sample/platform.goql", Platform)],
            RepositoryProjects.Settings,
            names
        );

        var led = names
            .Of("/sample/app.goql")
            .Where(x => x.Declaration?.FilePath == "/sample/platform.goql")
            .Select(x => Text(App, x.Location.TextSpan.Start, x.Location.TextSpan.Length))
            .ToList();

        await Assert.That(led).Contains("Operator");
        await Assert.That(led).Contains("Code");
        await Assert.That(led).DoesNotContain("platform.Operator");
        await Assert.That(led.Count(x => x == "Operator")).IsEqualTo(6);

        // The module in front of a type is a name of its own.
        await Assert
            .That(
                names
                    .Of("/sample/app.goql")
                    .Count(x =>
                        x.Kind == NameKind.Module
                        && Text(App, x.Location.TextSpan.Start, x.Location.TextSpan.Length)
                            == "platform"
                    )
            )
            .IsGreaterThanOrEqualTo(5);
        await Assert.That(led).Contains("slug");
    }

    // 072
    [Test]
    public async Task The_function_of_a_default_leads_to_its_declaration()
    {
        const string app =
            "module app;\nentity Seat { id: Int @primary; at: Date @default(platform.today()); }";

        const string platform =
            "module platform;\nfunction today(): Date = \"public.today\";\n"
            + "trait Dated { on: Date @default(today()); }";

        var names = new NameIndex();

        ProjectCheck.Run(
            [new("/sample/app.goql", app), new("/sample/platform.goql", platform)],
            RepositoryProjects.Settings,
            names
        );

        await Assert.That(Led(names, "/sample/app.goql", app)).Contains("today");
        await Assert.That(Led(names, "/sample/platform.goql", platform)).Contains("today");

        static IEnumerable<string> Led(NameIndex names, string path, string source) =>
            names
                .Of(path)
                .Where(x => x.Declaration?.FilePath == "/sample/platform.goql")
                .Select(x => Text(source, x.Location.TextSpan.Start, x.Location.TextSpan.Length));
    }

    private static string Text(string source, int start, int length) =>
        source.Substring(start, length);
}
