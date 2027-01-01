// Native-AOT smoke harness (US6, SC-001/SC-006; 005 US3/T039): exercises the public ORM surface — generated
// entities + bindings, schema apply, session CRUD, and generated DSL queries (entity + projection, required
// + optional params) — across BOTH providers, so PublishAot=true + full trimming analyze the whole stack
// (core + dialect framework + PostgreSQL + SQLite) and must report zero library-originated warnings. The
// PostgreSQL path runs for real when DATABASE_URL names a database, as in CI, and fails if it cannot; without
// it, it tries a local one and skips when there is none. The SQLite path always runs for real
// against an in-memory database (no Docker), proving the SQLite provider executes under Native AOT.

using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Tasks;
using Goodb.Abstractions.Sessions;
using Goodb.Aot.SmokeTests;
using Goodb.Aot.SmokeTests.Schema.Places;
using Goodb.Aot.SmokeTests.Schema.Smoke;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Microsoft.Data.Sqlite;
using Npgsql;

const string LocalDatabase =
    "Host=localhost;Port=5432;Database=smoke;Username=postgres;Password=postgres;Timeout=2;Command Timeout=2";

// Every statement of the two providers is logged, values included (050), so that the publish analyzes that path and the run
// goes through it.
var log = new CountingLog();

var requiredDatabase = Environment.GetEnvironmentVariable("DATABASE_URL");
var connectionString = requiredDatabase ?? LocalDatabase;

try
{
    await GoodbPostgres.EnsureCreatedAsync(connectionString);

    await using var factory = GoodbPostgres.CreateSessionFactory(
        connectionString,
        new PostgreSqlOptions { LoggerFactory = log, LogParameterValues = true }
    );

    if (!await ReadsAsExpected("PostgreSQL", factory))
    {
        return 1;
    }

    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var transaction = await connection.BeginTransactionAsync();

    await using var session = GoodbPostgres.CreateSession(
        connection,
        transaction,
        new PostgreSqlOptions { LoggerFactory = log, LogParameterValues = true }
    );

    if (!Matches("PostgreSQL", "shared", await Shared(session), "kept/-"))
    {
        return 1;
    }

    // 067: the application sets the value, and Goodb only reads and compares it.
    await using var setting = new NpgsqlCommand(
        "SELECT set_config('smoke.probe', 'absent', true)",
        connection,
        transaction
    );

    await setting.ExecuteNonQueryAsync();

    await using var probing = GoodbPostgres.CreateSession(
        connection,
        transaction,
        new SmokeSessionValues { Probe = "absent" }
    );

    if (!Matches("PostgreSQL", "probed", await Probed(probing), "0"))
    {
        return 1;
    }
}
catch (Exception ex) when (requiredDatabase is null)
{
    // No database was asked for: the publish already proved that the rooted code paths are AOT-clean.
    Console.WriteLine(
        $"Goodb AOT smoke (PostgreSQL): surface rooted; runtime skipped ({ex.GetType().Name})."
    );
}

// SQLite (in-memory, no Docker): runs for real under Native AOT, so the SQLite provider's connection,
// schema apply, command/query, and materialization paths are exercised — not merely rooted (005 FR-006).
const string sqliteConnectionString = "Data Source=smoke_aot;Mode=Memory;Cache=Shared";
await using (
    var sqliteFactory = GoodbSqlite.CreateSessionFactory(
        sqliteConnectionString,
        new SqliteOptions
        {
            LoggerFactory = log,
            LogParameterValues = true,
            ConfigureConnection = connection =>
            {
                connection.CreateFunction("goodb_absolute", (int value) => Math.Abs(value));

                // A Uuid is stored as a text in upper case.
                connection.CreateFunction(
                    "goodb_badge_id",
                    () => Guid.NewGuid().ToString("D").ToUpperInvariant()
                );
            },
        }
    )
)
{
    await GoodbSqlite.EnsureCreatedAsync(sqliteConnectionString);

    if (!await ReadsAsExpected("SQLite", sqliteFactory))
    {
        return 1;
    }

    await using var connection = new SqliteConnection(sqliteConnectionString);
    await connection.OpenAsync();
    await using var transaction = connection.BeginTransaction();

    await using var session = GoodbSqlite.CreateSession(
        connection,
        transaction,
        new SqliteOptions { LoggerFactory = log, LogParameterValues = true }
    );

    if (!Matches("SQLite", "shared", await Shared(session), "kept/-"))
    {
        return 1;
    }

    await using var probing = GoodbSqlite.CreateSession(
        connection,
        transaction,
        new SmokeSessionValues { Probe = "absent" }
    );

    if (!Matches("SQLite", "probed", await Probed(probing), "0"))
    {
        return 1;
    }
}

if (log.Written == 0)
{
    Console.Error.WriteLine("Goodb AOT smoke: nothing was logged.");
    return 1;
}

Console.WriteLine($"Goodb AOT smoke: {log.Written} entries logged.");

// Feature 014: the generator-emitted dialect-neutral schema snapshot is registered at module init
// (reflection-free) and must be reachable under Native AOT — roots + verifies the registry path.
var snapshot = Goodb.Abstractions.Migrations.SchemaSnapshotRegistry.Current;
if (snapshot is null || snapshot.Tables.Count == 0)
{
    Console.Error.WriteLine("Goodb AOT smoke: schema snapshot was not registered.");
    return 1;
}

Console.WriteLine(
    $"Goodb AOT smoke: schema snapshot registered with {snapshot.Tables.Count} table(s)."
);

// Feature 086 (Part 2): generated key JSON converters (1-part scalar + multi-part object)
// must serialize and deserialize under Native AOT with zero reflection.
var jsonOptions = new JsonSerializerOptions { TypeInfoResolver = new SmokeKeyJsonResolver() };
jsonOptions.MakeReadOnly();

#pragma warning disable CA2263 // GetTypeInfo<T>() came with .NET 11, and this also runs on .NET 10.
var itemKeyInfo = (JsonTypeInfo<ItemKey>)jsonOptions.GetTypeInfo(typeof(ItemKey));
var seatKeyInfo = (JsonTypeInfo<SeatKey>)jsonOptions.GetTypeInfo(typeof(SeatKey));
#pragma warning restore CA2263
var sampleItemId = Guid.Parse("11111111-2222-3333-4444-555555555555");
var sampleItemKey = new ItemKey(sampleItemId);
var itemKeyJson = JsonSerializer.Serialize(sampleItemKey, itemKeyInfo);
var itemKeyBack = JsonSerializer.Deserialize(itemKeyJson, itemKeyInfo);
var sampleSeatKey = new SeatKey(3, 4);
var seatKeyJson = JsonSerializer.Serialize(sampleSeatKey, seatKeyInfo);
var seatKeyBack = JsonSerializer.Deserialize(seatKeyJson, seatKeyInfo);

if (
    itemKeyJson != $"\"{sampleItemId:D}\""
    || itemKeyBack != sampleItemKey
    || seatKeyJson != "{\"Row\":3,\"Column\":4}"
    || seatKeyBack != sampleSeatKey
)
{
    Console.Error.WriteLine(
        $"Goodb AOT smoke: key JSON round-trip failed ({itemKeyJson}, {seatKeyJson})."
    );

    return 1;
}

Console.WriteLine($"Goodb AOT smoke: key JSON ok ({itemKeyJson}, {seatKeyJson}).");

return 0;

static async Task<bool> ReadsAsExpected(string provider, ISessionFactory factory)
{
    var items = await Items(factory);
    await using var session = await factory.OpenSessionAsync();

    return Matches(
            provider,
            "items",
            items,
            "snapshot key:1/0 name shape alone:note/- joined:note/- in:joined in:smoke match:43/some"
        )
        && Matches(provider, "places", await Places(session), "crossed/crossed/1 crossed:1")
        && Matches(provider, "group", await Group(session), "1 grouped grouped")
        && Matches(
            provider,
            "casts",
            await Casts(session),
            "7/7/7/7/7/7/7/-/-/-/A-3/True/0.75 -/-/-/-/-1.5/-1.5/-1.50/-/-/-/A-3/True/0.75 "
                + "-/-/-/-/-/-/-/True/-/-/A-3/True/0.75 -/-/-/-/-/-/-/-/True/-/A-3/True/0.75 "
                + "-/-/-/-/-/-/-/-/-/2026-12-30/A-3/True/0.75 -/-/-/-/-/-/-/-/-/-/A-3/True/0.75"
        )
        && Matches(provider, "bytes", await Files(session), "00FF00/- /- found:1 00FF00")
        && Matches(provider, "upsert", await Upserts(session), "0 - - 1 2/3.5")
        && Matches(
            provider,
            "crates",
            await Crates(session),
            "2 0 2,3 a/1.5/10:00Utc b/-/- c/-/- d/-/- e/2/-"
        )
        && Matches(provider, "parcels", await Parcels(session), "1:AB:Fast:2 2:CD:Slow:2 | 2")
        && Matches(provider, "receipts", await Receipts(session), "True/1:True/1")
        && Matches(provider, "functions", await Absolutes(session), "3/13")
        && Matches(
            provider,
            "clocks",
            await Clocks(session),
            "2018-01-14T23:30:00/2018-01-14/01:30:00/2018-01-14T02:00:00/2018-01-15T00:00:00"
        )
        && Matches(provider, "badges", await Badges(session), "True/one True")
        && Matches(provider, "tickets", await Tickets(session), "key open/1.5/Utc/0 1 5")
        && Matches(
            provider,
            "payments",
            await Payments(session),
            "18@10:00Utc 100@10:00Utc 10:00Utc 10:00Utc 10:00Utc own:True ids:3/True/False"
        )
        && Matches(provider, "totals", await Totals(session), "3/121/100/40.33/6,36,200/-")
        && Matches(provider, "pages", await PaymentPages(session), "100,18/3/True 100/1/True 3")
        && Matches(
            provider,
            "appointments",
            await Appointments(session),
            "09:00Unspecified/- 09:00Unspecified/- 09:00Unspecified/-"
        )
        && Matches(provider, "basket", await Basket(session), "next:4 2,3,1,4 100/9.5 b c")
        && Matches(provider, "into", await IntoTargets(session), "True/1/True b,a/9.5 7/back -")
        && Matches(provider, "seats", await Seats(session), "2/10:00Utc 1:1,2 1/1,2 none")
        && Matches(
            provider,
            "loans",
            await Loans(session),
            "mine none smoke.Loan.locker.tenant smoke.Loan.locker.tenant"
        )
        && Matches(
            provider,
            "locks",
            await Locks(session),
            provider == "PostgreSQL"
                ? "InvalidOperationException 1 mine"
                : "NotSupportedException NotSupportedException"
        )
        && Matches(provider, "stickers", await Stickers(session), "a,b/1.50/10:00Utc/1 a,b/1")
        && Matches(
            provider,
            "shares",
            await Shares(session),
            "3.444444444444/-15.4999999999995/3.333333333333"
        );
}

static bool Matches(string provider, string reading, string read, string expected)
{
    Console.WriteLine($"Goodb AOT smoke ({provider}): {reading} {read}");

    if (read == expected)
    {
        return true;
    }

    Console.Error.WriteLine($"Goodb AOT smoke ({provider}): {reading} should be {expected}");

    return false;
}

static async Task<string> Probed(ISession session)
{
    var count = 0;

    await foreach (var _ in session.ProbedBadges())
    {
        count++;
    }

    return count.ToString(CultureInfo.InvariantCulture);
}

// A unit kept and one left without commit, both savepoints of a transaction of the application (051), which is rolled back
// when this returns.
static async Task<string> Shared(ISession session)
{
    var (kept, dropped) = (Guid.NewGuid(), Guid.NewGuid());

    await using (var unit = await session.JoinOrBeginTransactionAsync())
    {
        await session.CreateItem(kept, $"kept-{kept}", 1, "{}");
        await unit.CommitAsync();
    }

    await using (await session.JoinOrBeginTransactionAsync())
    {
        await session.CreateItem(dropped, $"dropped-{dropped}", 1, "{}");
    }

    var first = await session.GetAsync(new ItemKey(kept)) is null ? "-" : "kept";
    var second = await session.GetAsync(new ItemKey(dropped)) is null ? "-" : "dropped";

    return $"{first}/{second}";
}

// Rows written from a list of records and from one record (055), an empty list among them.
static async Task<string> Crates(ISession session)
{
    var first = Random.Shared.Next(1, int.MaxValue - 10);
    var packed = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);

    var written = await session.AddCrates([
        new NewCrate(first, "a", 1.5m, packed),
        new NewCrate(first + 1, "b", null, null),
    ]);

    var none = await session.AddCrates([]);
    var noneReturned = await session.AddCratesReturning([]);

    var returned = await session.AddCratesReturning([
        new NewCrate(first + 2, "c", null, null),
        new NewCrate(first + 3, "d", null, null),
    ]);

    if (noneReturned.Count != 0)
    {
        throw new InvalidOperationException($"Expected empty list, got {noneReturned.Count}.");
    }

    await session.AddCrate(new NewCrate(first + 4, "e", 2m, null));

    var read = new StringBuilder();
    read.Append(
        CultureInfo.InvariantCulture,
        $"{written} {none} {string.Join(',', returned.Select(id => id - first).Order())}"
    );

    await foreach (var crate in session.CratesFrom(first))
    {
        read.Append(
            CultureInfo.InvariantCulture,
            $" {crate.Label}/{crate.Weight?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-"}/"
        );
        read.Append(
            crate.Packed is { } packedAt
                ? packedAt.ToString("HH:mm", CultureInfo.InvariantCulture) + packedAt.Kind
                : "-"
        );
    }

    return read.ToString();
}

// What one session committed, in its own transaction and in the one a unit begins, as another session reads it: by
// key, by a filter, through a composition and with its collection.
static async Task<string> Items(ISessionFactory factory)
{
    var id = Guid.NewGuid();
    var name = $"smoke-{id}";

    await using (var writing = await factory.OpenSessionAsync())
    {
        await writing.CreateItemWithNote(Guid.NewGuid(), $"alone-{id}", Guid.NewGuid(), "note");

        await using var transaction = await writing.BeginTransactionAsync();
        await writing.CreateItem(id, name, 1, "{\"k\":1}");
        await writing.CreateItemWithNote(Guid.NewGuid(), $"joined-{id}", Guid.NewGuid(), "note");
        await transaction.CommitAsync();
    }

    await using var session = await factory.OpenSessionAsync();
    var read = new StringBuilder();

    await using (
        var reading = await session.BeginTransactionAsync(
            new SessionTransactionOptions
            {
                Isolation = IsolationLevel.RepeatableRead,
                IsReadOnly = true,
            }
        )
    )
    {
        read.Append(await session.GetAsync(new ItemKey(id)) is null ? "- " : "snapshot ");
        await reading.CommitAsync();
    }

    if (await session.GetAsync(new ItemKey(id)) is { } loaded && loaded.Name == name)
    {
        read.Append(CultureInfo.InvariantCulture, $"key:{loaded.Quantity}/{loaded.Version} ");
    }

    await foreach (var item in session.ItemsByName(name))
    {
        read.Append(item.Id == id && item.Name == name ? "name " : "other ");
    }

    await foreach (var row in session.ItemNames(0))
    {
        read.Append(row.Id == id && row.Name == name ? "shape " : string.Empty);
    }

    foreach (var origin in new[] { "alone", "joined" })
    {
        await foreach (var item in session.ItemNotes($"{origin}-{id}"))
        {
            read.Append(item.Name == $"{origin}-{id}" ? $"{origin}:" : "other:");

            foreach (var note in item.Notes)
            {
                read.Append(
                    CultureInfo.InvariantCulture,
                    $"{note.Text}/{note.Stars?.ToString() ?? "-"} "
                );
            }
        }
    }

    // Lists of a value type, a reference type and a byte.
    await foreach (var item in session.ItemsIn([id], [$"joined-{id}"], [7], 0))
    {
        read.Append(CultureInfo.InvariantCulture, $"in:{item.Name.Split('-')[0]} ");
    }

    await foreach (var row in session.ItemsMatching(id.ToString()))
    {
        var label = row.Label == $"joined-{id}!" ? "match" : "other";
        read.Append(CultureInfo.InvariantCulture, $"{label}:{row.Size}/{row.Kind} ");
    }

    return read.ToString().TrimEnd();
}

// An upsert of each kind, on a new row and on an existing one.
static async Task<string> Places(ISession session)
{
    var id = Guid.NewGuid();
    await session.OpenPlace(id, "crossed", Guid.NewGuid());

    var read = new StringBuilder();

    await foreach (var place in session.Place(id))
    {
        read.Append(
            CultureInfo.InvariantCulture,
            $"{place.Name}/{place.Kept.Name}/{place.Kept.Quantity}"
        );
    }

    foreach (var kept in await session.KeptPlaces(id))
    {
        read.Append(CultureInfo.InvariantCulture, $" {kept.Name}:{kept.Quantity}");
    }

    return read.ToString();
}

static async Task<string> Upserts(ISession session)
{
    var name = $"tally-{Guid.NewGuid()}";

    var started = await session.StartTally(name);
    var ignored = await session.StartTally(name);
    var kept = await session.KeepTally(name);
    var created = await session.CountHit($"{name}-new", 1.25m);
    await session.CountHit(name, 1.25m);
    var counted = await session.CountHit(name, 2.25m);

    return string.Create(
        CultureInfo.InvariantCulture,
        $"{started} {ignored?.ToString(CultureInfo.InvariantCulture) ?? "-"} {kept?.ToString(CultureInfo.InvariantCulture) ?? "-"} {created.Hits} {counted.Hits}/{counted.Total:0.0}"
    );
}

// What the database and the schema fill: the key, the defaults and the version, and a key written over.
static async Task<string> Tickets(ISession session)
{
    var opened = await session.OpenTicket("first");
    var version = await session.CloseTicket(opened.Id);
    var written = Random.Shared.Next(1_000_000, int.MaxValue / 2);
    var imported = await session.ImportTicket(written, "imported");

    return string.Create(
        CultureInfo.InvariantCulture,
        $"{(opened.Id > 0 ? "key" : "none")} {opened.Status}/{opened.Weight:0.0}/{opened.OpenedAt.Kind}/{opened.Version} {version} {(imported.Id == written ? imported.Version : -1)}"
    );
}

// One text of each kind and one that is no value, each read as every type that a text is cast to (092).
static async Task<string> Casts(ISession session)
{
    var key = Guid.NewGuid();
    string[] texts = ["7", "-1.50", key.ToString("D"), "true", "2026-12-30", "seven"];
    var read = new List<string>();

    foreach (var text in texts)
    {
        var id = Guid.NewGuid();
        await session.CreateItem(id, text, 3, "{}");
        var row = (await session.CastItem(id)).Single();

        read.Add(
            string.Join(
                '/',
                Text(row.Tiny),
                Text(row.Small),
                Text(row.Whole),
                Text(row.Big),
                Text(row.Single),
                Text(row.Wide),
                Text(row.Exact),
                row.Key is { } found ? (found == key).ToString() : "-",
                row.Flag?.ToString() ?? "-",
                row.Day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-",
                row.Label,
                row.Own == id.ToString("D"),
                row.Rate.ToString("0.00", CultureInfo.InvariantCulture)
            )
        );
    }

    return string.Join(' ', read);

    static string Text<T>(T? value)
        where T : struct, IFormattable =>
        value?.ToString(null, CultureInfo.InvariantCulture) ?? "-";
}

// The units of a group, one of them with its SQL assembled when it runs.
static async Task<string> Group(ISession session)
{
    var id = Guid.NewGuid();
    var name = $"grouped-{id}";

    await session.CreateItem(id, "ungrouped", 1, "{}");

    var read = new StringBuilder().Append(await session.Items.Rename(id, name));

    await foreach (var item in session.Items.ById(id))
    {
        read.Append(item.Name == name ? " grouped" : " other");
    }

    await foreach (var item in session.Items.Named(name))
    {
        read.Append(item.Id == id ? " grouped" : " other");
    }

    return read.ToString();
}

// Decimals that text order would get wrong, and a local time, read directly and through a collection.
static async Task<string> Payments(ISession session)
{
    var ten = new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc);
    var order = Random.Shared.Next();
    var first = Random.Shared.Next();

    await session.CreateOrder(order);
    await session.CreatePayment(first, 100m, ten.ToLocalTime(), order);
    await session.CreatePayment(first + 1, 18m, ten, order);
    await session.CreatePayment(first + 2, 3m, ten, order);

    var read = new StringBuilder();

    await foreach (var payment in session.PaymentsAbove(9m))
    {
        if (payment.Id >= first && payment.Id <= first + 2)
        {
            read.Append(
                CultureInfo.InvariantCulture,
                $"{payment.Amount:G29}@{payment.At:HH:mm}{payment.At.Kind} "
            );
        }
    }

    var own = false;

    await foreach (var row in session.OrderPayments(order))
    {
        foreach (var payment in row.Payments)
        {
            read.Append(CultureInfo.InvariantCulture, $"{payment.At:HH:mm}{payment.At.Kind} ");
        }

        // The generated comparer of the key, through the index of the set.
        own = row.Payments.SetEquals([.. row.Payments]);
    }

    read.Append(CultureInfo.InvariantCulture, $"own:{own}");

    await foreach (var row in session.OrderPaymentIds(order))
    {
        read.Append(
            CultureInfo.InvariantCulture,
            $" ids:{row.Payments.Count}/{row.Payments.Contains(first)}/{row.Payments.Contains(first - 1)}"
        );
    }

    return read.ToString();
}

// A Decimal changed in place and computed with: the same digits on both providers.
static async Task<string> Shares(ISession session)
{
    var order = Random.Shared.Next();
    var payment = Random.Shared.Next();

    await session.CreateOrder(order);
    await session.CreatePayment(
        payment,
        10m,
        new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        order
    );
    await session.RaisePayment(payment, 1m);

    var read = new StringBuilder();

    await foreach (var row in session.PaymentShares(payment))
    {
        read.Append(CultureInfo.InvariantCulture, $"{row.Third:G29}/{row.Fee:G29}/{row.Rest:G29}");
    }

    return read.ToString();
}

// A key of two columns: looked up by its struct, bound by its parts, and joined on both.
static async Task<string> Seats(ISession session)
{
    var row = Random.Shared.Next();
    var at = new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc);
    var id = Random.Shared.Next();

    await session.AddSeat(row, 2, at);
    await session.AddSeat(row, 3, at);
    var key = new SeatKey(row, 2);
    await session.Book(id, key);

    var read = new StringBuilder();

    if (await session.GetAsync(key) is { } seat)
    {
        read.Append(CultureInfo.InvariantCulture, $"{seat.Column}/{seat.At:HH:mm}{seat.At.Kind} ");
    }

    await foreach (var booking in session.BookingsOf(key))
    {
        read.Append(
            CultureInfo.InvariantCulture,
            $"{(booking.Id == id ? 1 : 0)}:{(booking.Seat.Row == row ? 1 : 0)},{booking.Seat.Column} "
        );
    }

    await foreach (var found in session.SeatBookings(key))
    {
        foreach (var booking in found.Bookings)
        {
            read.Append(
                CultureInfo.InvariantCulture,
                $"{(booking.Id == id ? 1 : 0)}/{(booking.Seat.Row == row ? 1 : 0)},{booking.Seat.Column} "
            );
        }
    }

    read.Append(await session.GetAsync(new SeatKey(row, 4)) is null ? "none" : "some");

    return read.ToString();
}

// Two tenants have a locker of the same number: a loan takes that of its own tenant, and one without a locker reads none.
static async Task<string> Loans(ISession session)
{
    var tenant = Random.Shared.Next(1, int.MaxValue - 1);
    var lent = Random.Shared.Next();
    var reserved = Random.Shared.Next();

    await session.AddLocker(tenant, 7, "mine");
    await session.AddLocker(tenant + 1, 7, "theirs");
    await session.Lend(lent, tenant, new LockerKey(tenant, 7));
    await session.Reserve(reserved, tenant);

    var read = new StringBuilder();

    await foreach (var loan in session.LoanById(lent))
    {
        read.Append(loan.Locker?.Label ?? "none").Append(' ');
    }

    await foreach (var loan in session.LoanById(reserved))
    {
        read.Append(loan.Locker?.Label ?? "none");
    }

    // A locker of another tenant: C# finds it for the insert, and the statement for the update.
    read.Append(' ')
        .Append(
            await Mismatch(async () =>
                await session.Lend(lent + 1, tenant, new LockerKey(tenant + 1, 7))
            )
        );

    read.Append(' ')
        .Append(
            await Mismatch(async () => await session.MoveLoan(lent, new LockerKey(tenant + 1, 7)))
        );

    return read.ToString();
}

// The locker of a tenant, locked outside a transaction and inside one.
static async Task<string> Locks(ISession session)
{
    var tenant = Random.Shared.Next(1, int.MaxValue - 1);
    await session.AddLocker(tenant, 1, "mine");

    var read = new StringBuilder();
    read.Append(await Locked(session, tenant));

    await using var transaction = await session.BeginTransactionAsync();
    read.Append(' ').Append(await Locked(session, tenant));
    await transaction.CommitAsync();

    return read.ToString();
}

// How many rows the lock gives and their labels, or the refusal.
static async Task<string> Locked(ISession session, int tenant)
{
    var labels = new StringBuilder();
    var count = 0;

    try
    {
        await foreach (var locker in session.LockersLocked(tenant))
        {
            count++;
            labels.Append(' ').Append(locker.Label);
        }
    }
    catch (Exception exception)
        when (exception is InvalidOperationException or NotSupportedException)
    {
        return exception.GetType().Name;
    }

    return $"{count.ToString(CultureInfo.InvariantCulture)}{labels}";
}

// Types of the user filled by a shape: a class, structs, a Set compared by its key, a list, a map and an optional object.
static async Task<string> IntoTargets(ISession session)
{
    var item = Guid.NewGuid();
    var name = $"typed {item}";
    var note = Guid.NewGuid();
    var basket = Random.Shared.Next();
    var line = Random.Shared.Next(int.MaxValue - 2);
    var tenant = Random.Shared.Next();
    var loan = Random.Shared.Next(int.MaxValue - 2);
    var day = new DateOnly(2024, 1, 1);
    var read = new StringBuilder();

    await session.CreateItemWithNote(item, name, note, "noted");
    await session.CreateBasket(basket);
    await session.CreateBasketLine(line, basket, "a", 1, day, 9.5m);
    await session.CreateBasketLine(line + 1, basket, "b", 2, day.AddDays(1), 100m);
    await session.AddLocker(tenant, 7, "back");
    await session.Lend(loan, tenant, new LockerKey(tenant, 7));
    await session.Reserve(loan + 1, tenant);

    await foreach (var row in session.TypedItem(name))
    {
        read.Append(
            CultureInfo.InvariantCulture,
            $"{row.Name == name}/{row.Notes.Count}/{row.Notes.Contains(new TypedNote(note, "other"))} "
        );
    }

    await foreach (var row in session.TypedBasket(basket))
    {
        var codes = string.Join(',', row.Lines.Select(x => x.Code));
        read.Append(CultureInfo.InvariantCulture, $"{codes}/{row.ByCode["a"].Price:G29} ");
    }

    foreach (var id in new[] { loan, loan + 1 })
    {
        await foreach (var row in session.TypedLoan(id))
        {
            read.Append(row.Locker is { } locker ? $"7/{locker.Label} " : "-");
        }
    }

    return read.ToString();
}

static async Task<string> Mismatch(Func<Task> write)
{
    try
    {
        await write();

        return "accepted";
    }
    catch (SharedPartMismatchException x)
    {
        return $"{x.Entity}.{x.Reference}.{x.Member}";
    }
}

// A list in its order, by a Decimal, and maps of a text key, a value key and a date key.
static async Task<string> Basket(ISession session)
{
    var basket = Random.Shared.Next();
    var line = Random.Shared.Next(int.MaxValue - 4);
    var due = new DateOnly(2024, 1, 1);

    await session.CreateBasket(basket);
    await session.CreateBasketLine(line, basket, "a", 1, due, 9.5m);
    await session.CreateBasketLine(line + 1, basket, "b", 2, due.AddDays(1), 100m);
    await session.CreateBasketLine(line + 2, basket, "c", 3, due.AddDays(2), 10m);

    var read = new StringBuilder();
    var next = await session.AddBasketLine(line + 3, basket, "d", due.AddDays(3), 1m);
    read.Append(CultureInfo.InvariantCulture, $"next:{next} ");

    await foreach (var row in session.BasketContents(basket))
    {
        read.Append(string.Join(',', row.Lines));

        read.Append(
            CultureInfo.InvariantCulture,
            $" {row.ByCode["b"].Price:G29}/{row.ByCode["a"].Price:G29} {row.ByPosition[2].Code} {row.ByDue[due.AddDays(2)]}"
        );
    }

    return read.ToString();
}

// Aggregates of a collection of Decimals, its values as a list, and a joined row that is not there.
// A collection of each kind is written, changed, searched and read through the codec of the providers.
static async Task<string> Stickers(ISession session)
{
    var drawer = Random.Shared.Next();
    var sticker = Random.Shared.Next();
    var tag = $"a{sticker}";
    var at = new DateTime(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);
    await session.CreateDrawer(drawer);
    await session.CreateSticker(
        sticker,
        drawer,
        new System.Collections.Generic.HashSet<string> { tag },
        [1.50m],
        new System.Collections.Generic.HashSet<TimeOnly> { new(9, 30) }
    );
    await session.ChangeSticker(sticker, "b", at);

    var alone = "";

    await foreach (var row in session.Sticker(tag))
    {
        var tags = string.Join(',', row.Tags.Select(x => x == tag ? "a" : x).Order());
        var seen = row.Seen["last"];
        alone = string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{tags}/{row.Amounts[0]}/{seen:HH:mm}{seen.Kind}/{row.Alarms.Count}"
        );
    }

    var inside = "";

    await foreach (var row in session.DrawerStickers(drawer))
    {
        var label = row.Labels[0];
        var tags = string.Join(',', label.Tags.Select(x => x == tag ? "a" : x).Order());
        inside = $"{tags}/{label.Alarms.Count}";
    }

    return $"{alone} {inside}";
}

static async Task<string> Totals(ISession session)
{
    var order = Random.Shared.Next();
    var first = Random.Shared.Next();
    var at = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    await session.CreateOrder(order);
    await session.CreatePayment(first, 100m, at, order);
    await session.CreatePayment(first + 1, 18m, at, order);
    await session.CreatePayment(first + 2, 3m, at, order);

    var read = new StringBuilder();

    await foreach (var row in session.OrderTotals(order, 2m))
    {
        var scaled = string.Join(
            ',',
            row.Scaled.Select(x => x.ToString("G29", CultureInfo.InvariantCulture))
        );

        read.Append(
            CultureInfo.InvariantCulture,
            $"{row.Count}/{row.Total:G29}/{row.Largest:G29}/{row.Mean:0.00}/{scaled}/{row.Agenda?.ToString(CultureInfo.InvariantCulture) ?? "-"}"
        );
    }

    return read.ToString();
}

// Feature 056: a query without 'from' returning a page, aggregates and a single count in one round trip.
static async Task<string> PaymentPages(ISession session)
{
    var order = Random.Shared.Next();
    var first = Random.Shared.Next();
    var at = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    await session.CreateOrder(order);
    await session.CreatePayment(first, 100m, at, order);
    await session.CreatePayment(first + 1, 18m, at, order);
    await session.CreatePayment(first + 2, 3m, at, order);

    var all = await session.PaymentPage(order, offset: 0);
    var large = await session.PaymentPage(order, offset: 0, min_amount: 50m);
    var count = await session.PaymentCount(order);

    var allAmounts = string.Join(
        ',',
        all.Items.Select(x => x.Amount.ToString("G29", CultureInfo.InvariantCulture))
    );

    var largeAmounts = string.Join(
        ',',
        large.Items.Select(x => x.Amount.ToString("G29", CultureInfo.InvariantCulture))
    );

    return string.Create(
        CultureInfo.InvariantCulture,
        $"{allAmounts}/{all.Total}/{all.HasLarge} {largeAmounts}/{large.Total}/{large.HasLarge} {count}"
    );
}

// Types of the user (045), bound and read through their converters.
static async Task<string> Parcels(ISession session)
{
    ParcelId[] ids = [ParcelId.From(1), ParcelId.From(2)];
    var read = new StringBuilder();

    // The PostgreSQL database of a second run holds them already.
    if (!await HasParcels(session, ids))
    {
        await session.SendParcel(ids[0], new Tracking("AB"), Speed.Fast);
        await session.SendParcel(ids[1], new Tracking("CD"), Speed.Slow);
    }

    await foreach (var row in session.Parcels(ids, null))
    {
        read.Append(
            CultureInfo.InvariantCulture,
            $"{row.Id.Value}:{row.Tracking.Code}:{row.Speed}:{row.Last?.Value} "
        );
    }

    read.Append('|');

    await foreach (var row in session.Parcels(ids, Speed.Slow))
    {
        read.Append(CultureInfo.InvariantCulture, $" {row.Id.Value}");
    }

    return read.ToString();
}

static async Task<bool> HasParcels(ISession session, ParcelId[] ids)
{
    await foreach (var _ in session.Parcels(ids, null))
    {
        return true;
    }

    return false;
}

// A key that the database fills, of a type of the user (045), returned, read by its reference and given back.
static async Task<string> Receipts(ISession session)
{
    var parcel = new ParcelKey(ParcelId.From(1));
    var key = await session.AddReceipt(parcel);
    var found = new System.Collections.Generic.List<ReceiptId>();

    await foreach (var receipt in session.ReceiptsOf(parcel))
    {
        found.Add(receipt.Id);
    }

    // A second run on the same database finds no receipt of the first, which was dropped.
    var dropped = await session.DropReceipt(key);

    return $"{key.Value > 0}/{found.Count}:{found.Contains(key)}/{dropped}";
}

// São Paulo had daylight saving time in January of 2018 (093).
static async Task<string> Clocks(ISession session)
{
    var row = await session.Clocks(
        new DateTime(2018, 1, 15, 1, 30, 0, DateTimeKind.Utc),
        "America/Sao_Paulo"
    );

    return string.Create(
        CultureInfo.InvariantCulture,
        $"{row.Local:s}/{row.Day:yyyy-MM-dd}/{row.Time:HH:mm:ss}/{row.Midnight:s}/{row.Earlier:s}"
    );
}

// Calls of a function of the database in a query without 'from', read as a record.
static async Task<string> Absolutes(ISession session)
{
    var row = await session.Absolutes(-3);

    return string.Create(CultureInfo.InvariantCulture, $"{row.Own}/{row.Shifted}");
}

// Each insert calls the function and gives back the key that it wrote (066).
static async Task<string> Badges(ISession session)
{
    var one = await session.AddBadge("one");
    var two = await session.AddBadge("two");

    return $"{one.Id != Guid.Empty}/{one.Label} {one.Id != two.Id}";
}

static async Task<string> Files(ISession session)
{
    byte[] content = [0x00, 0xFF, 0x00];
    var owner = Random.Shared.Next();
    var file = Random.Shared.Next(int.MaxValue - 1);

    await session.CreateFolder(owner);
    await session.CreateFile(file, content, owner);
    await session.CreateFile(file + 1, [], owner);

    var stored = await session.GetAsync(new FileKey(file));
    var sameContent = await session.FilesOfContent([content]).ToListAsync();
    var folder = (await session.FolderFiles(owner).ToListAsync()).Single();

    // The PostgreSQL database of a second run holds the files of the first.
    var found = sameContent.Count(x => x.Id == file || x.Id == file + 1);
    var files = folder.Files.OrderBy(x => x.Id).Select(x => $"{Hex(x.Content)}/{Hex(x.Preview)}");

    return $"{string.Join(' ', files)} found:{found} {Hex(stored!.Content)}";

    static string Hex(byte[]? value) => value is null ? "-" : Convert.ToHexString(value);
}

// A wall-clock time, read directly and through a collection, has no kind on either side.
static async Task<string> Appointments(ISession session)
{
    var nine = new DateTime(2024, 1, 1, 9, 0, 0);
    var agenda = Random.Shared.Next();

    await session.CreateAgenda(agenda);
    await session.CreateAppointment(Random.Shared.Next(), nine, agenda);

    var read = new StringBuilder();

    await foreach (var appointment in session.AppointmentsAt(nine))
    {
        if (appointment.Agenda.Id == agenda)
        {
            Describe(read, appointment.Starts, appointment.Cancelled);
        }
    }

    await foreach (var row in session.AgendaAppointments(agenda))
    {
        foreach (var appointment in row.Appointments)
        {
            Describe(read, appointment.Starts, appointment.Cancelled);
        }
    }

    await foreach (var appointment in session.AppointmentsIn([nine]))
    {
        if (appointment.Agenda.Id == agenda)
        {
            Describe(read, appointment.Starts, appointment.Cancelled);
        }
    }

    return read.ToString().TrimEnd();

    static void Describe(StringBuilder read, DateTime starts, DateTime? cancelled) =>
        read.Append(
            CultureInfo.InvariantCulture,
            $"{starts:HH:mm}{starts.Kind}/{cancelled?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "-"} "
        );
}

internal sealed class SmokeKeyJsonResolver : IJsonTypeInfoResolver
{
    public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
    {
        if (type == typeof(ItemKey))
        {
            return JsonMetadataServices.CreateValueInfo<ItemKey>(
                options,
                new ItemKey.JsonConverter()
            );
        }

        if (type == typeof(SeatKey))
        {
            return JsonMetadataServices.CreateValueInfo<SeatKey>(
                options,
                new SeatKey.JsonConverter()
            );
        }

        return null;
    }
}
