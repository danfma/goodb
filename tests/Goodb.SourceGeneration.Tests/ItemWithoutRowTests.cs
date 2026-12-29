namespace Goodb.SourceGeneration.Tests;

/// <summary>An item of a map that a shape names without the row of the map (047): the message says what to write.</summary>
public sealed class ItemWithoutRowTests
{
    private const string Schema = """
        module app;
        entity City { id: Int @primary; venues: Set<Venue>(owner: city); main: Venue?; }
        entity Venue {
          id: Int @primary;
          city: City;
          shifts: Map<String, Shift>(key: name);
          tags: Map<String, Int>;
        }
        entity Shift { id: Int @primary; venue: Venue; name: String; rules { unique(venue, name); } }
        """;

    private static string[] Refused(string query) =>
        Filled.Diagnostics(Schema, $"query read() {{ {query} }}");

    [Test]
    [Arguments("""x = shifts["N"] { id }""", "v.shifts[key]")]
    [Arguments("""x = shifts["N"]""", "v.shifts[key]")]
    [Arguments("""x = shifts["N"]?.name""", "v.shifts[key]")]
    [Arguments("""x = tags["N"]""", "v.tags[key]")]
    public async Task The_row_of_a_query_is_written_by_its_alias(string value, string written)
    {
        var refused = Refused($$"""from v in Venue select v { id, {{value}} }""");

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).StartsWith("ORM405 ");
        await Assert.That(refused[0]).Contains($"write '{written}'");
    }

    [Test]
    public async Task The_row_of_a_reference_is_written_by_its_path()
    {
        var refused = Refused("""from c in City select c { main: { x = shifts["N"] { id } } }""");

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).Contains("write 'c.main.shifts[key]'");

        var written = Refused(
            """from c in City select c { main: { x = c.main.shifts["N"] { id } } }"""
        );

        await Assert.That(written).IsEmpty();
    }

    [Test]
    public async Task The_elements_of_a_collection_are_named_by_a_query_in_parentheses()
    {
        var refused = Refused(
            """from c in City select c { venues: { id, x = shifts["N"] { id } } }"""
        );

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).Contains("'= (from venue in c.venues select venue { … })'");
        await Assert.That(refused[0]).Contains("'venue.shifts[key]'");

        var written = Refused(
            """
            from c in City
            select c { venues = (from venue in c.venues select venue { id, x = venue.shifts["N"] { id } }) }
            """
        );

        await Assert.That(written).IsEmpty();
    }
}
