// Native-AOT smoke harness (US6, SC-001/SC-006; 005 US3/T039): exercises the public ORM surface — generated
// entities + bindings, schema apply, session CRUD, and generated DSL queries (entity + projection, required
// + optional params) — across BOTH providers, so PublishAot=true + full trimming analyze the whole stack
// (core + dialect framework + PostgreSQL + SQLite) and must report zero library-originated warnings. The
// PostgreSQL path is rooted but skips at runtime when no database is present; the SQLite path runs for real
// against an in-memory database (no Docker), proving the SQLite provider executes under Native AOT.

using System;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Goodb.Abstractions.Sessions;
using Goodb.Aot.SmokeTests.Schema.Smoke;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;

const string ExpectedPayments = "18@10:00Utc 100@10:00Utc 10:00Utc 10:00Utc 10:00Utc";

const string ExpectedAppointments = "09:00Unspecified/- 09:00Unspecified/-";

const string ExpectedGroup = "1 grouped grouped";

const string connectionString =
    "Host=localhost;Port=5432;Database=smoke;Username=postgres;Password=postgres;Timeout=2;Command Timeout=2";

try
{
    await GoodbPostgres.EnsureCreatedAsync(connectionString);

    await using var factory = GoodbPostgres.CreateSessionFactory(connectionString);
    await using var session = await factory.OpenSessionAsync();

    var id = Guid.NewGuid();
    await session.CreateItem(id, "smoke", 1, "{\"k\":1}", 0);

    var loaded = await session.GetAsync<Item>(id);
    Console.WriteLine(loaded?.Name);

    await session.CreateItemWithNote(Guid.NewGuid(), "smoke-with", Guid.NewGuid(), "note");

    await foreach (var item in session.ItemNotes("smoke-with"))
    {
        Console.WriteLine($"{item.Name}: {item.Notes[0].Text}");
    }

    await foreach (var item in session.ItemsByName("smoke"))
    {
        Console.WriteLine(item.Name);
    }

    await foreach (var row in session.ItemNames(0))
    {
        Console.WriteLine(row.Name);
    }

    Console.WriteLine($"Goodb AOT smoke (PostgreSQL): group {await Group(session, id)}");

    Console.WriteLine($"Goodb AOT smoke (PostgreSQL): payments {await Payments(session)}");

    Console.WriteLine($"Goodb AOT smoke (PostgreSQL): appointments {await Appointments(session)}");
}
catch (Exception ex)
{
    // No database in the AOT publish/run environment — the point is that the rooted code paths are
    // AOT-clean, not that they connect.
    Console.WriteLine(
        $"Goodb AOT smoke (PostgreSQL): surface rooted; runtime skipped ({ex.GetType().Name})."
    );
}

// SQLite (in-memory, no Docker): runs for real under Native AOT, so the SQLite provider's connection,
// schema apply, command/query, and materialization paths are exercised — not merely rooted (005 FR-006).
const string sqliteConnectionString = "Data Source=smoke_aot;Mode=Memory;Cache=Shared";
await using (var sqliteFactory = GoodbSqlite.CreateSessionFactory(sqliteConnectionString))
{
    await GoodbSqlite.EnsureCreatedAsync(sqliteConnectionString);

    var sqliteId = Guid.NewGuid();
    await using (var session = await sqliteFactory.OpenSessionAsync())
    {
        await using var transaction = await session.BeginTransactionAsync();
        await session.CreateItem(sqliteId, "smoke-sqlite", 1, "{\"k\":1}", 0);
        await session.CreateItemWithNote(Guid.NewGuid(), "smoke-with", Guid.NewGuid(), "note");
        await transaction.CommitAsync();
    }

    await using (var session = await sqliteFactory.OpenSessionAsync())
    {
        var loaded = await session.GetAsync<Item>(sqliteId);
        Console.WriteLine($"Goodb AOT smoke (SQLite): loaded '{loaded?.Name}'.");

        var grouped = await Group(session, sqliteId);
        Console.WriteLine($"Goodb AOT smoke (SQLite): group {grouped}");

        if (grouped != ExpectedGroup)
        {
            Console.Error.WriteLine($"Goodb AOT smoke: expected {ExpectedGroup}");
            return 1;
        }

        var payments = await Payments(session);
        Console.WriteLine($"Goodb AOT smoke (SQLite): payments {payments}");

        if (payments != ExpectedPayments)
        {
            Console.Error.WriteLine($"Goodb AOT smoke: expected {ExpectedPayments}");
            return 1;
        }

        var appointments = await Appointments(session);
        Console.WriteLine($"Goodb AOT smoke (SQLite): appointments {appointments}");

        if (appointments != ExpectedAppointments)
        {
            Console.Error.WriteLine($"Goodb AOT smoke: expected {ExpectedAppointments}");
            return 1;
        }

        await foreach (var item in session.ItemsByName("smoke-sqlite"))
        {
            Console.WriteLine(item.Name);
        }

        await foreach (var item in session.ItemNotes("smoke-with"))
        {
            Console.WriteLine(
                $"{item.Name}: {item.Notes[0].Text}, stars {item.Notes[0].Stars?.ToString() ?? "null"}"
            );
        }
    }
}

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

return 0;

// The units of a group, one of them with its SQL assembled when it runs.
static async Task<string> Group(ISession session, Guid id)
{
    var renamed = await session.Items.Rename(id, "grouped");
    var read = new StringBuilder().Append(renamed);

    await foreach (var item in session.Items.ById(id))
    {
        read.Append(' ').Append(item.Name);
    }

    await foreach (var item in session.Items.Named("grouped"))
    {
        read.Append(' ').Append(item.Name);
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

    await foreach (var row in session.OrderPayments(order))
    {
        foreach (var payment in row.Payments)
        {
            read.Append(CultureInfo.InvariantCulture, $"{payment.At:HH:mm}{payment.At.Kind} ");
        }
    }

    return read.ToString().TrimEnd();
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
        if (appointment.AgendaId == agenda)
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

    return read.ToString().TrimEnd();

    static void Describe(StringBuilder read, DateTime starts, DateTime? cancelled) =>
        read.Append(
            CultureInfo.InvariantCulture,
            $"{starts:HH:mm}{starts.Kind}/{cancelled?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "-"} "
        );
}
