using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests;

// Feature 036: a unit that names an entity through an alias (035) means the entity, and keeps what was written, with
// its place, which hover and rename need.
public sealed class EntityAliasUseTests
{
    private const string Text = """
        module shop;

        alias Buyer = Customer;

        entity Customer {
          id: Int @primary;
        }

        query through_alias() { from c in Buyer join d in Buyer on d.id == c.id select c }

        query by_name() { from c in Customer select c }

        mutation remove() { delete Buyer c where c.id == 1 }

        mutation remove_by_name() { delete Customer c where c.id == 1 }
        """;

    [Test]
    public async Task A_query_keeps_the_alias_of_its_source_and_of_its_join()
    {
        var body = Units().Queries.Single(x => x.Name == "through_alias").Body;

        var source = body.SourceSegments[0];
        var joined = body.Clauses.OfType<JoinClause>().Single().Entity;

        await Assert.That(source.Text).IsEqualTo("Customer");
        await Assert.That(source.AliasName).IsEqualTo("Buyer");
        await Assert.That(Written(source.Location)).IsEqualTo("Buyer");
        await Assert.That(joined.Text).IsEqualTo("Customer");
        await Assert.That(joined.AliasName).IsEqualTo("Buyer");
        await Assert.That(Written(joined.Location)).IsEqualTo("Buyer");
    }

    [Test]
    public async Task A_mutation_keeps_the_alias_of_the_entity_it_writes()
    {
        var command = Units().Commands.Single(x => x.Name == "remove");

        await Assert.That(command.RootEntity).IsEqualTo("Customer");
        await Assert.That(command.RootAliasName).IsEqualTo("Buyer");
        await Assert.That(Written(command.RootLocation!)).IsEqualTo("Buyer");
    }

    [Test]
    public async Task An_entity_written_by_its_name_has_no_alias()
    {
        var units = Units();

        var query = units.Queries.Single(x => x.Name == "by_name");
        var command = units.Commands.Single(x => x.Name == "remove_by_name");

        await Assert.That(query.Body.SourceSegments[0].AliasName).IsNull();
        await Assert.That(command.RootAliasName).IsNull();
    }

    private static UnitParseResult Units() =>
        ProjectCheck
            .Run(
                [new ProjectFile("schema/shop.goql", Text)],
                new ProjectSettings("", "", NamingConvention.SnakeCase, default)
            )
            .Files[0]
            .Units;

    private static string Written(LocationInfo location) =>
        Text.Substring(location.TextSpan.Start, location.TextSpan.Length);
}
