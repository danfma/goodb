namespace Goodb.SourceGeneration.Tests;

/// <summary>A key is known by the columns that its members give, which a composite reference completes (040).</summary>
public sealed class CompletedKeyTests
{
    private const string Venue = """
        module app;
        entity Venue { buffet: Uuid; id: Int; shifts: Map<String, Shift>(key: name); rules { primary(buffet, id); } }
        """;

    private static string Schema(string constraint) =>
        $$"""
            {{Venue}}
            entity Shift {
              id: Int @primary;
              buffet: Uuid;
              venue: Venue by (buffet shared, id);
              name: String;
              other: String;
              rules {
                {{constraint}}
              }
            }
            """;

    private static string Upsert(string target) =>
        $$"""
            mutation put(id: Int, buffet: Uuid, venue: Venue, name: String) {
              insert Shift s matched by {{target}} { s.id = id, s.buffet = buffet, s.venue = venue, s.name = name, s.other = name }
              else discard
            }
            """;

    [Test]
    [Arguments("unique(buffet, venue, name);", "s.buffet, s.venue, s.name")]
    [Arguments("unique(buffet, venue, name);", "s.venue, s.name")]
    [Arguments("unique(venue, name);", "s.buffet, s.venue, s.name")]
    public async Task A_key_is_taken_however_its_columns_are_named(string constraint, string target)
    {
        await Assert.That(Filled.Diagnostics(Schema(constraint), Upsert(target))).IsEmpty();
        await Assert.That(Filled.CompileErrors(Schema(constraint), Upsert(target))).IsEmpty();
    }

    // Unique in its buffet, and so in each venue of the buffet.
    [Test]
    public async Task A_map_takes_a_key_that_is_unique_over_a_shared_column()
    {
        await Assert.That(Filled.Diagnostics(Schema("unique(buffet, name);"))).IsEmpty();
    }

    [Test]
    [Arguments("unique(buffet, venue, name, other);")]
    [Arguments("unique(buffet, other);")]
    [Arguments("unique(other, name);")]
    public async Task A_key_that_does_not_determine_the_element_is_refused(string constraint)
    {
        var refused = Filled.Diagnostics(Schema(constraint));

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).StartsWith("ORM179 ");
    }

    [Test]
    [Arguments("s.venue")]
    [Arguments("s.buffet, s.name")]
    [Arguments("s.venue, s.venue, s.name")]
    public async Task A_target_that_is_no_key_is_refused(string target)
    {
        var refused = Filled.Diagnostics(Schema("unique(buffet, venue, name);"), Upsert(target));

        await Assert.That(refused).IsNotEmpty();
    }

    // 'venue' writes 'venue_id' and 'buffet' the column that it shares: both are of the key.
    [Test]
    [Arguments("s.venue, s.name", "s.buffet = buffet")]
    [Arguments("s.buffet, s.venue, s.name", "s.venue = venue")]
    public async Task A_column_of_the_target_is_not_assigned(string target, string assignment)
    {
        var units = $$"""
            mutation put(id: Int, buffet: Uuid, venue: Venue, name: String) {
              insert Shift s matched by {{target}} { s.id = id, s.buffet = buffet, s.venue = venue, s.name = name, s.other = name }
              else update { {{assignment}} }
            }
            """;

        var refused = Filled.Diagnostics(Schema("unique(buffet, venue, name);"), units);

        await Assert.That(refused).Count().IsEqualTo(1);
        await Assert.That(refused[0]).StartsWith("ORM091 ");
    }

    [Test]
    [Arguments("s.other = name")]
    [Arguments("s.venue = venue")]
    public async Task A_target_that_names_no_member_is_only_refused(string assignment)
    {
        var units = $$"""
            mutation put(id: Int, buffet: Uuid, venue: Venue, name: String) {
              insert Shift s matched by s.nope { s.id = id, s.buffet = buffet, s.venue = venue, s.name = name, s.other = name }
              else update { {{assignment}} }
            }
            """;

        var refused = Filled.Diagnostics(Schema("unique(buffet, venue, name);"), units);

        await Assert.That(refused).IsNotEmpty();
        await Assert
            .That(refused.Where(x => x.StartsWith("CS8785", StringComparison.Ordinal)))
            .IsEmpty();
    }
}
