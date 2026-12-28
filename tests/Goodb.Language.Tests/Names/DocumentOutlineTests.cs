using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Documentation;
using Goodb.SourceGeneration.Emit;

namespace Goodb.SourceGeneration.Names;

/// <summary>What a file declares, as an editor lists it (039).</summary>
public sealed class DocumentOutlineTests
{
    private const string Text = """
        module app;

        scalar Code extending String;

        alias Label = String;

        trait Owned {
          owner_name: String;
        }

        record Address {
          city: String;
        }

        entity Menu extending Owned {
          id: Int @primary;
          dishes: Set<Menu>;
        }

        function slug(value: String): String = "lower";

        query one() { from m in Menu select m }

        query count_menus() {
          select (from m in Menu select m).Count()
        }

        group admin {
          mutation drop_all() { delete Menu m }

          query summary() {
            select { total = (from m in Menu select m).Count() }
          }
        }
        """;

    [Test]
    public async Task Declarations_nest_in_what_holds_them()
    {
        await Assert
            .That(
                Told(DocumentOutline.Of("/sample/app.goql", Text, NamingConvention.SnakeCase), "")
            )
            .IsEqualTo(
                """
                Module app
                Scalar Code
                Alias Label
                Trait Owned
                  Member owner_name
                Record Address
                  Member city
                Entity Menu
                  Member id
                  Member dishes
                DatabaseFunction slug
                Query one
                Query count_menus
                Group admin
                  Mutation drop_all
                  Query summary
                """.Replace("\r\n", "\n")
            );
    }

    [Test]
    public async Task A_declaration_spans_all_of_itself_and_selects_its_name()
    {
        var symbols = DocumentOutline.Of("/sample/app.goql", Text, NamingConvention.SnakeCase);
        var group = symbols.Single(x => x.Kind == NameKind.Group);
        var unit = symbols.Single(x => x.Name == "one");
        var rowless = symbols.Single(x => x.Name == "count_menus");

        await Assert.That(Written(group.Range)).StartsWith("group admin {");
        await Assert.That(Written(group.Range)).EndsWith("}");
        await Assert.That(Written(group.Selection)).IsEqualTo("admin");
        await Assert.That(Written(unit.Range)).EndsWith("select m }");
        await Assert.That(Written(rowless.Range)).StartsWith("query count_menus()");
        await Assert.That(Written(rowless.Range)).EndsWith("}");
        await Assert.That(Written(rowless.Selection)).IsEqualTo("count_menus");
    }

    [Test]
    public async Task A_file_with_a_syntax_error_lists_what_was_read()
    {
        var symbols = DocumentOutline.Of(
            "/sample/app.goql",
            "module app;\nentity A { id: Int @primary; }\nentity B {",
            NamingConvention.SnakeCase
        );

        await Assert.That(symbols.Select(x => x.Name)).Contains("A");
    }

    [Test]
    public async Task What_a_declaration_does_not_hold_whole_is_not_inside_of_it()
    {
        var symbols = DocumentOutline.Of(
            "/sample/app.goql",
            "module \n\nquery a() { from u in A select u }",
            NamingConvention.SnakeCase
        );

        await Assert.That(symbols.All(x => x.Children.Count == 0)).IsTrue();
        await Assert.That(symbols.Select(x => x.Name)).Contains("a");
    }

    private static string Written(TextSpan span) =>
        Text.Replace("\r\n", "\n").Substring(span.Start, span.Length);

    private static string Told(IReadOnlyList<OutlineSymbol> symbols, string indentation) =>
        string.Join(
            "\n",
            symbols.Select(x =>
                $"{indentation}{x.Kind} {x.Name}"
                + (x.Children.Count == 0 ? "" : "\n" + Told(x.Children, indentation + "  "))
            )
        );
}
