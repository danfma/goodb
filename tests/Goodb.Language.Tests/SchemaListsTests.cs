using System.Linq;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// 099: each list of a schema says what it is for, so that nobody forgets a kind of view.
public sealed class SchemaListsTests
{
    private const string Schema = """
        module app

        abstract entity Named { name: String }

        entity User extending Named { id: Int @primary }

        external entity Account { id: Int @primary }

        external view Revenue { total: Decimal }

        view UserNames {
          from u in User
          select { u.name }
        }
        """;

    [Test]
    public async Task What_has_columns_of_its_own_is_no_template_and_no_view_with_a_query()
    {
        await Assert.That(Names(Read().Tables)).IsEqualTo("Account Revenue User");
    }

    [Test]
    public async Task What_is_read_by_name_has_both_kinds_of_view()
    {
        await Assert.That(Names(Read().ReadByName)).IsEqualTo("Account Revenue User UserNames");
    }

    [Test]
    public async Task A_reference_leads_to_no_kind_of_view()
    {
        var schema = Read();

        await Assert.That(Names(schema.Referable)).IsEqualTo("Account Named User");
        await Assert.That(Names(schema.Reachable)).IsEqualTo("Account Named User");
    }

    [Test]
    public async Task A_reference_finds_the_entity_and_not_the_view_of_its_name_in_another_module()
    {
        var said = Problems(
            "module a\nexternal view Shop { total: Decimal }",
            """
            module b

            entity Shop { id: Int @primary }

            entity Sale { id: Int @primary; shop: Shop }

            query of_shop(shop: Shop) { from s in Sale where s.shop == shop select s }
            """
        );

        await Assert.That(said).IsEmpty();
    }

    [Test]
    public async Task What_is_said_of_a_reference_to_an_external_view_is_the_same_whatever_reads_it()
    {
        var said = Problems(
            "module a\nexternal view Revenue { total: Decimal }",
            """
            module b

            entity Sale { id: Int @primary; revenue: a.Revenue }

            query all() { from s in Sale select s }

            view Kept {
              from s in Sale
              select { s.id; s.revenue }
            }
            """
        );

        await Assert.That(said).IsEqualTo("ORM689 ORM098");
    }

    private static string Problems(params string[] texts) =>
        string.Join(
            " ",
            ProjectCheck
                .Run(
                    [.. texts.Select((x, i) => new ProjectFile($"schema/{i}.goql", x))],
                    new ProjectSettings("", "", NamingConvention.SnakeCase, default)
                )
                .Diagnostics.Select(x => x.Descriptor.Id)
        );

    private static SchemaModel Read() =>
        ProjectCheck
            .Run(
                [new ProjectFile("schema/app.goql", Schema)],
                new ProjectSettings("", "", NamingConvention.SnakeCase, default)
            )
            .Files[0]
            .Schema;

    private static string Names(System.Collections.Generic.IEnumerable<EntityModel> entities) =>
        string.Join(
            " ",
            entities.Select(x => x.Name).OrderBy(x => x, System.StringComparer.Ordinal)
        );
}
