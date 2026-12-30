using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Names;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// The files of a project read through the library alone, as what reads the schema that a snapshot carries does.
public sealed class AliasReadingTests
{
    [Test]
    public async Task The_files_read_together_give_the_model_without_the_aliases()
    {
        var models = SchemaReader.ReadAll(
            [
                ("schema/app.goql", "module app; entity A { id: Key @primary; }"),
                ("schema/types.goql", "module app; alias Key = Uuid;"),
            ],
            NamingConvention.SnakeCase
        );

        await Assert.That(models.All(x => x.IsValid)).IsTrue();
        await Assert
            .That(models[0].Entities.Single().Properties.Single().DslType)
            .IsEqualTo("Uuid");
    }

    [Test]
    public async Task A_file_that_uses_a_broken_alias_is_not_valid_and_says_nothing()
    {
        var models = SchemaReader.ReadAll(
            [
                ("schema/app.goql", "module app; entity A { id: Key @primary; }"),
                ("schema/types.goql", "module app; alias Key = Nothing;"),
            ],
            NamingConvention.SnakeCase
        );

        await Assert.That(models[0].IsValid).IsFalse();
        await Assert.That(models[0].Diagnostics).IsEmpty();
        await Assert.That(models[1].Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM320");
    }

    // The alias is still the list that it names, so that the member says nothing more.
    [Test]
    [Arguments("alias Lines = List<Line>(order: position);")]
    [Arguments("alias Lines = List<Line>();")]
    [Arguments("alias Items = List<Line>; alias Lines = Items(order: position);")]
    public async Task Options_in_an_alias_are_sent_to_the_member(string alias)
    {
        var schema = SchemaReader.Read(
            "schema/app.goql",
            $$"""
            module app; {{alias}}
            entity Invoice { id: Uuid @primary; lines: Lines(order: position); }
            entity Line { id: Uuid @primary; position: Int; invoice: Invoice; }
            """,
            NamingConvention.SnakeCase
        );

        var problem = schema.Diagnostics.Single();

        await Assert.That(problem.Descriptor.Id).IsEqualTo("ORM300");

        await Assert
            .That(problem.MessageArgs.Single())
            .IsEqualTo("an alias takes no options; write them on the member, after 'Lines'");
    }

    [Test]
    public async Task Options_that_are_not_closed_take_nothing_of_the_next_declaration()
    {
        var schema = SchemaReader.Read(
            "schema/app.goql",
            """
            module app; alias Lines = List<Line>(
            entity Invoice { id: Uuid @primary; lines: Lines; }
            entity Line { id: Uuid @primary; invoice: Invoice; }
            """,
            NamingConvention.SnakeCase
        );

        await Assert.That(schema.Entities.Select(x => x.Name)).IsEquivalentTo(["Invoice", "Line"]);
        await Assert.That(schema.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM300");
        await Assert.That(schema.Diagnostics.Select(x => x.Descriptor.Id)).DoesNotContain("ORM002");
    }

    [Test]
    public async Task An_optional_alias_is_refused_after_its_options_too()
    {
        var schema = SchemaReader.Read(
            "schema/app.goql",
            """
            module app; alias Lines = List<Line>(order: id)?;
            entity Line { id: Uuid @primary; }
            """,
            NamingConvention.SnakeCase
        );

        await Assert
            .That(schema.Diagnostics.Select(x => x.Descriptor.Id))
            .IsEquivalentTo(["ORM300", "ORM322"]);
    }

    [Test]
    public async Task A_long_chain_of_aliases_is_followed_without_recursion()
    {
        var chain = string.Join(
            ' ',
            Enumerable.Range(0, 20000).Select(x => $"alias A{x} = A{x + 1};")
        );
        var schema = SchemaReader.Read(
            "schema/app.goql",
            $"module app; {chain} alias A20000 = Int; entity E {{ id: A0 @primary; }}",
            NamingConvention.SnakeCase
        );

        await Assert.That(schema.IsValid).IsTrue();
        await Assert.That(schema.Entities.Single().Properties.Single().DslType).IsEqualTo("Int");
    }

    // Two assemblies may give one path to two files (SchemaSource).
    [Test]
    public async Task Two_files_of_one_path_keep_each_its_own_module()
    {
        var models = SchemaReader.ReadAll(
            [
                ("schema/app.goql", "module a; alias Key = Uuid; entity A { id: Key @primary; }"),
                ("schema/app.goql", "module b; alias Key = Int; entity B { id: Key @primary; }"),
            ],
            NamingConvention.SnakeCase
        );

        await Assert
            .That(
                string.Join(
                    " ",
                    models.Select(x => x.Entities.Single().Properties.Single().DslType)
                )
            )
            .IsEqualTo("Uuid Int");
    }

    [Test]
    public async Task Two_files_of_one_path_are_told_each_its_own_problem()
    {
        var models = SchemaReader.ReadAll(
            [
                ("schema/app.goql", "module a; alias Key = Nope;"),
                ("schema/app.goql", "module a; alias Other = Nada;"),
            ],
            NamingConvention.SnakeCase
        );

        await Assert.That(models[0].Diagnostics.Count).IsEqualTo(1);
        await Assert.That(models[1].Diagnostics.Count).IsEqualTo(1);
    }

    // The text to write names the alias, and holds only what the type behind it takes.
    [Test]
    [Arguments(
        "scalar Code extending Text { constraint max_length(3); }",
        "'scalar Code extending Text @max_length(3)'"
    )]
    [Arguments(
        "entity E { id: Int @primary; code: Text { constraint max_length(3); } }",
        "'code: Text @max_length(3)'"
    )]
    [Arguments(
        "trait Coded { code: Text; constraint unique on (code); }",
        "'unique(code)' in 'rules' of 'trait Coded'"
    )]
    public async Task An_old_form_with_an_alias_shows_its_new_text(string declaration, string shown)
    {
        var schema = SchemaReader.Read(
            "schema/app.goql",
            $"module app; alias Text = String; {declaration}",
            NamingConvention.SnakeCase
        );

        var problem = schema.Diagnostics.Single();

        await Assert.That(problem.Descriptor.Id).IsEqualTo("ORM105");
        await Assert.That(string.Join(" ", problem.MessageArgs)).Contains(shown);
    }

    [Test]
    public async Task An_old_form_with_an_alias_does_not_show_what_its_type_refuses()
    {
        var schema = SchemaReader.Read(
            "schema/app.goql",
            "module app; alias Whole = Int; scalar Code extending Whole { constraint max_length(3); }",
            NamingConvention.SnakeCase
        );

        var removed = schema.Diagnostics.Single(x => x.Descriptor.Id == "ORM105");

        await Assert.That(string.Join(" ", removed.MessageArgs)).DoesNotContain("@max_length(");
    }

    [Test]
    public async Task Two_units_over_an_entity_whose_composite_key_reaches_a_broken_alias_both_stay_silent()
    {
        var files = new ProjectFile[]
        {
            new("/sample/types.goql", "module app; alias Broken = Nothing;"),
            new("/sample/parent.goql", "module app; entity Parent { id: Broken @primary; }"),
            new(
                "/sample/child.goql",
                """
                module app;

                entity Child {
                    parent: Parent;
                    seq: Int;

                    rules {
                        primary(parent, seq);
                    }
                }
                """
            ),
            new(
                "/sample/queries.goql",
                """
                module app;

                query first_query() { from c in Child where c.seq == 1 && c.missing == 1 select c { seq } }
                query second_query() { from c in Child where c.seq == 2 && c.missing == 2 select c { seq } }
                """
            ),
        };

        var result = ProjectCheck.Run(files, RepositoryProjects.Settings);

        var queryDiagnostics = result
            .Files.Single(x => x.Path == "/sample/queries.goql")
            .Diagnostics;

        await Assert.That(queryDiagnostics).IsEmpty();
    }
}
