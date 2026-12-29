using System.Data.Common;
using Goodb.Migrations.Applying;
using Goodb.Providers.ConformanceTests.Schema.CompletedKeys;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A unique key that a composite reference completes is a key wherever one is looked for (040).</summary>
public sealed class CompletedKeyConformanceTests
{
    private const string Migration = """
        create module completed;
        create entity Venue { buffet: Uuid; id: Int; rules { primary(buffet, id); } }
        create entity Shift {
          id: Int @primary;
          buffet: Uuid;
          venue: Venue by (buffet shared, id);
          name: String;

          rules {
            unique(buffet, venue, name);
            unique(buffet, venue, id);
          }
        }
        create entity Booking { id: Int @primary; buffet: Uuid; venue: Venue by (buffet shared, id); shift: Shift by (venue shared, id); }
        """;

    private static readonly Guid Buffet = Guid.Parse("0a000000-0000-4000-8000-00000000000a");

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task The_database_takes_the_key_that_the_reference_completes(string provider)
    {
        await using var harness = await ProviderHarness.CreateAsync(provider);
        await using var session = await harness.Factory.OpenSessionAsync();
        await session.AddVenue(Buffet, 1);
        var venue = new VenueKey(Buffet, 1);

        await session.PutShift(1, venue, Buffet, "Night", "first");
        await session.PutShift(2, venue, Buffet, "Night", "second");
        await Assert
            .That(await session.PutShiftOfVenue(3, venue, Buffet, "Night", "third"))
            .IsEqualTo(1);
        await session.PutShift(4, venue, Buffet, "Day", "day");
        await session.AddBooking(1, Buffet, venue, 1);

        var read = (await session.Venues().ToListAsync()).Single();

        await Assert.That(read.Shifts["Night"].Note).IsEqualTo("third");
        await Assert.That(read.Shifts.Count).IsEqualTo(2);
        await Assert.That(read.Roster.Count).IsEqualTo(2);
        await Assert.That(read.Night!.Id).IsEqualTo(1);

        var booked = (await session.Bookings().ToListAsync()).Single();

        await Assert.That(booked.Shift.Note).IsEqualTo("third");

        // The shift of another venue is not of the venue of the booking.
        await session.AddVenue(Buffet, 2);

        await Assert
            .That(async () => await session.AddBooking(2, Buffet, new VenueKey(Buffet, 2), 1))
            .Throws<DbException>();
    }

    [Test]
    public async Task On_PostgreSql_a_migration_creates_the_foreign_key_over_the_completed_key()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        var applier = new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion);

        var report = await applier.ApplyAsync(LanguageMigrations.Directory(Migration));

        await Assert.That(report.Refusal?.Message).IsNull();
    }

    [Test]
    public async Task On_SQLite_a_migration_creates_the_foreign_key_over_the_completed_key()
    {
        await using var database = SqliteAppliedDatabase.Create();

        var report = await database.ApplyAsync(Migration);

        await Assert.That(report.Refusal?.Message).IsNull();
    }
}
