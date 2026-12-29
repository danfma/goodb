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

    [Test]
    public async Task Outline_covers_atomic_blocks_key_parts_and_PostgreSQL_alone_declarations()
    {
        const string combined = """
            module billing;

            entity Enrollment {
              tenant_id: Int;
              id: Int;

              rules {
                primary(tenant_id, id);
              }
            }

            entity Sheet {
              tenant_id: Int;
              enrollment: Enrollment(tenant_id: tenant_id);
              day: Int;
              prefix: String;
              code: String;
              price: Decimal?;

              rules {
                primary(tenant_id, enrollment.id);
                unique(tenant_id, enrollment.id, day);
                check((price ?? 0) * 2 <= 100 && prefix + "-" + code != "");
                unique(day, where: (price ?? 0) >= 0, name: "active_day");
              }
            }

            mutation record_sheet(tenant_id: Int, enrollment: Enrollment, day: Int, price: Decimal?) {
              with saved = atomic(mode: "checkpoint") {
                with first = (insert Sheet s matched by s.tenant_id, s.enrollment.id, s.day { s.tenant_id = tenant_id s.enrollment = enrollment s.day = day s.prefix = "a" s.code = "b" s.price = price }
                  else update { s.price ??= price } returning s.day)
                update Sheet s where s.day == first set { s.price ??= price }
              }
              update Sheet s where s.day == saved set { s.price ??= price }
            }
            """;

        var symbols = DocumentOutline.Of(
            "/sample/billing.goql",
            combined,
            NamingConvention.SnakeCase
        );

        await Assert
            .That(Told(symbols, ""))
            .IsEqualTo(
                """
                Module billing
                Entity Enrollment
                  Member tenant_id
                  Member id
                  Rules rules
                Entity Sheet
                  Member tenant_id
                  Member enrollment
                  Member day
                  Member prefix
                  Member code
                  Member price
                  Rules rules
                Mutation record_sheet
                """.Replace("\r\n", "\n")
            );

        var mutation = symbols.Single(x => x.Name == "record_sheet");
        var normalized = combined.Replace("\r\n", "\n");
        var span = normalized.Substring(mutation.Range.Start, mutation.Range.Length);

        await Assert.That(span).StartsWith("mutation record_sheet(");
        await Assert.That(span).EndsWith("}");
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
