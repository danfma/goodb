using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

/// <summary>What a project is told of its views (099): the same as the build, and one thing of a view half written.</summary>
public sealed class ViewEditorTests
{
    private const string Schema = """
        module sales

        entity Shop { id: Int @primary; name: String; code: String }

        entity Sale {
          id: Int @primary
          shop: Shop
          other: Shop?
          amount: Decimal
          note: String?
        }
        """;

    [Test]
    public async Task Its_members_are_those_of_the_select()
    {
        var view = Resolved(
            "view Large { from s in Sale where s.amount > 10 select { s.shop; s.other; s.amount; memo = s.note; name = s.shop.name } }"
        );

        await Assert
            .That(
                view.Model.Properties.Select(x =>
                    $"{x.Name}: {x.DslType}{(x.IsNullable ? "?" : "")}"
                )
            )
            .IsEquivalentTo(["amount: Decimal", "memo: String?", "name: String"]);

        await Assert
            .That(
                view.Model.References.Select(x =>
                    $"{x.Name}: {x.TargetEntity}{(x.IsRequired ? "" : "?")}"
                )
            )
            .IsEquivalentTo(["shop: Shop", "other: Shop?"]);

        await Assert
            .That(string.Join(", ", view.Columns))
            .IsEqualTo("shop_id, other_id, amount, memo, name");

        await Assert.That(((SelectBlock)view.Statement).Items.Count).IsEqualTo(5);
        await Assert.That(view.Name).IsEqualTo(new TableRef("sales", "large"));
    }

    [Test]
    public async Task It_reads_what_the_views_that_it_reads_do()
    {
        var project = Check(
            """
            view Named { from l in Large select { l.name } }
            view Large { from s in Sale select { name = s.shop.name } }
            """
        );

        var named = project.Entities.Views.Views.Single(x => x.Model.Name == "Named");

        await Assert.That(project.Diagnostics).IsEmpty();
        await Assert
            .That(string.Join(", ", named.Model.View!.Reads))
            .IsEqualTo("sales.Sale, sales.Shop");
    }

    [Test]
    [Arguments("view")]
    [Arguments("view Large")]
    [Arguments("view Large {")]
    [Arguments("view Large { from")]
    [Arguments("view Large { from s in Sale")]
    [Arguments("view Large { from s in Sale where s.amount >")]
    [Arguments("view Large { from s in Sale select")]
    [Arguments("view Large { from s in Sale select {")]
    [Arguments("view Large { from s in Sale select { s.")]
    [Arguments("view Large { from s in Sale select { s.amount }")]
    public async Task One_half_written_is_told_one_thing(string written)
    {
        var alone = Check(written);

        var read = Check($"query q() {{ from l in Large select {{ l.amount }} }}\n\n{written}");

        await Assert.That(alone.Diagnostics).HasSingleItem();

        await Assert.That(alone.Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM001");

        // Without its name there is no view that the query could mean.
        await Assert.That(read.Diagnostics.Count).IsEqualTo(written == "view" ? 2 : 1);
    }

    // As those of an entity: nothing is said of the members, nor of who reads the view.
    [Test]
    [Arguments("rules", "ORM001")]
    [Arguments("rules {", "ORM001, ORM001, ORM622")]
    [Arguments("rules { primary", "ORM001, ORM001, ORM036")]
    [Arguments("rules { primary(", "ORM001, ORM001, ORM001")]
    [Arguments("rules { primary(amount", "ORM001, ORM001, ORM001")]
    [Arguments("rules { primary(amount) }", "ORM001")]
    public async Task Rules_half_written_are_told_as_they_are_written(string rules, string expected)
    {
        var said = Check(
            $"@materialized view Large {{ from s in Sale select {{ s.amount }} {rules}"
        ).Diagnostics;

        await Assert
            .That(
                string.Join(", ", said.Select(x => x.Descriptor.Id).Order(StringComparer.Ordinal))
            )
            .IsEqualTo(expected);
    }

    // One error, of what is missing, and none of what is not written yet.
    [Test]
    [Arguments("refresh", "ORM001")]
    [Arguments("refresh Kept", "ORM001")]
    [Arguments("refresh Kept concurrently", "ORM001")]
    [Arguments("refresh Kept con }", "ORM001")]
    [Arguments("refresh Kept }", "")]
    public async Task A_refresh_half_written_is_told_once(string written, string expected)
    {
        var said = Check(
            $"@materialized view Kept {{ from s in Sale select {{ s.amount }} rules {{ primary(amount) }} }} mutation m() {{ {written}"
        ).Diagnostics;

        await Assert.That(string.Join(", ", said.Select(x => x.Descriptor.Id))).IsEqualTo(expected);
    }

    [Test]
    public async Task A_member_that_its_rules_name_is_that_of_the_select()
    {
        var text =
            $"{Schema}\n\n@materialized view Large {{ from s in Sale select {{ s.amount; memo = s.note }} rules {{ index(memo) }} }}";

        var names = new NameIndex();

        ProjectCheck.Run(
            [new ProjectFile("app.goql", text)],
            new ProjectSettings("", "", NamingConvention.SnakeCase, default),
            names
        );

        var used = names.At("app.goql", text.IndexOf("(memo)", StringComparison.Ordinal) + 1)!;

        await Assert
            .That(used.Declaration!.TextSpan.Start)
            .IsEqualTo(text.IndexOf("memo = s.note", StringComparison.Ordinal));
    }

    [Test]
    public async Task One_of_an_unknown_entity_is_told_that_alone()
    {
        var project = Check(
            """
            view Large { from s in Sales select { s.amount } }
            query q() { from l in Large select { l.nothing } }
            """
        );

        await Assert
            .That(project.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM010"]);
    }

    [Test]
    public async Task Two_members_of_one_column_are_an_error()
    {
        var project = Check("view Large { from s in Sale select { s.shop; shop_id = s.id } }");

        await Assert
            .That(project.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM013"]);
    }

    [Test]
    [Arguments("l.amount", "amount: Decimal")]
    [Arguments("l.memo", "memo = s.note")]
    public async Task A_member_is_declared_where_its_name_is_written_first(
        string use,
        string declaration
    )
    {
        var text =
            $"{Schema}\n\nview Large {{ from s in Sale select {{ s.amount; memo = s.note }} }}\nquery q() {{ from l in Large select {{ {use} }} }}";

        var names = new NameIndex();

        ProjectCheck.Run(
            [new ProjectFile("app.goql", text)],
            new ProjectSettings("", "", NamingConvention.SnakeCase, default),
            names
        );

        var used = names.At("app.goql", text.IndexOf(use, StringComparison.Ordinal) + 2)!;

        await Assert
            .That(used.Declaration!.TextSpan.Start)
            .IsEqualTo(text.IndexOf(declaration, StringComparison.Ordinal));
    }

    private static Goodb.SourceGeneration.Views.ResolvedView Resolved(string view)
    {
        var project = Check(view);

        return project.Diagnostics.Count == 0
            ? project.Entities.Views.Views.Single()
            : throw new InvalidOperationException(
                string.Join("\n", project.Diagnostics.Select(x => x.Message))
            );
    }

    private static CheckedProject Check(string units) =>
        ProjectCheck.Run(
            [new ProjectFile("app.goql", $"{Schema}\n\n{units}")],
            new ProjectSettings("", "", NamingConvention.SnakeCase, default)
        );
}
