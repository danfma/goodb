using Goodb.Abstractions.Entities;
using Goodb.Abstractions.Providers;
using Goodb.Abstractions.Querying;
using Goodb.Abstractions.Sessions;
using Goodb.Core.Migrations;
using Goodb.PostgreSqlAlone.Tests.Schema.Couriers;
using Goodb.Provider.PostgreSql;
using Goodb.Provider.Sqlite;
using Goodb.Testing.PostgreSql;
using Goodb.UserTypes.Persistence.Absence;
using Microsoft.Extensions.Logging;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.PostgreSqlAlone.Tests;

/// <summary>
/// 077: a project of PostgreSQL alone beside a library of both databases, in one application and one session.
/// </summary>
public sealed class PostgreSqlAloneRunTests
{
    private const string Property = "GoodbDatabase";

    [Test]
    public async Task On_PostgreSQL_one_session_runs_both()
    {
        await using var database = await PostgresDatabase.CreateAsync();
        await GoodbPostgres.EnsureCreatedAsync(database.ConnectionString);
        await using var factory = GoodbPostgres.CreateSessionFactory(database.ConnectionString);
        await using var session = await factory.OpenSessionAsync();

        await session.AddParcel(1, "AB");
        var returned = await session.AddParcelReturning(2, "CD");
        await session.AddParcels([new ParcelRow(3, "EF")]);
        await session.AddTwoParcels(4, 5, "GH");
        await session.AddTwoParcelsAtomically(6, 7, "IJ");

        await using (var transaction = await session.BeginTransactionAsync())
        {
            await session.AddTwoParcelsCheckpoint(8, 9, "KL");
            await transaction.CommitAsync();
        }

        var streamed = await StreamedAsync(session, [new ParcelRow(10, "MN")]);
        await session.AddEmptySheet(1);

        var overview = await session.ParcelOverview();

        await Assert.That(returned.Code).IsEqualTo("CD");
        await Assert.That(streamed.Select(x => x.Code)).IsEquivalentTo(["MN"]);
        await Assert.That((await session.ParcelCount()).Total).IsEqualTo(10);
        await Assert.That(overview.Total).IsEqualTo(10);
        await Assert.That(overview.HasAny).IsTrue();
        await Assert.That(overview.Items.Count).IsEqualTo(10);

        await Assert
            .That(await CodesAsync(session))
            .IsEquivalentTo(["ab", "cd", "ef", "gh", "gh", "ij", "ij", "kl", "kl", "mn"]);

        await Assert.That((await session.GetAsync<Parcel>(1))!.Code).IsEqualTo("AB");
        await Assert.That(await session.GetAsync<Sheet>(1)).IsNotNull();
    }

    [Test]
    public async Task On_SQLite_the_schema_is_not_created_and_nothing_runs()
    {
        await using var database = SqliteFile.Create();

        var refusal = await Assert
            .That(async () => await GoodbSqlite.EnsureCreatedAsync(database.ConnectionString))
            .Throws<NotSupportedException>();

        await Assert.That(refusal!.Message).Contains(Property);
        await Assert.That(await database.TablesAsync()).IsEmpty();
    }

    // A session in a transaction refuses another, so the refusal of the schema has to come before the initializer
    // does anything with the session.
    [Test]
    public async Task On_SQLite_the_schema_is_refused_before_the_session_is_used()
    {
        await using var database = SqliteFile.Create();
        await using var source = GoodbSqlite.CreateDataSource(database.ConnectionString);
        await using var session = await source.OpenAsync();
        await session.BeginAsync();

        await RefusesAsync(async () => await SchemaInitializer.EnsureCreatedAsync(session));
    }

    [Test]
    public async Task On_SQLite_the_session_runs_the_library_and_refuses_every_unit_before_any_statement()
    {
        await using var database = SqliteFile.Create();
        await database.CreateTablesAsync("absence");
        using var log = new SqlLog();

        await using var factory = GoodbSqlite.CreateSessionFactory(
            database.ConnectionString,
            new SqliteOptions { LoggerFactory = log }
        );

        await using var session = await factory.OpenSessionAsync();

        await RefusesAsync(async () => await session.AddParcel(1, "AB"));
        await RefusesAsync(async () => await session.AddParcelReturning(1, "AB"));
        await RefusesAsync(async () => await session.AddParcels([]));
        await RefusesAsync(async () => await session.AddParcels([new ParcelRow(1, "AB")]));
        await RefusesAsync(async () => await session.AddTwoParcels(1, 2, "AB"));
        await RefusesAsync(async () => await session.AddTwoParcelsAtomically(1, 2, "AB"));
        await RefusesAsync(async () => await session.AddTwoParcelsCheckpoint(1, 2, "AB"));
        await RefusesAsync(async () => await StreamedAsync(session, []));
        await RefusesAsync(async () => await StreamedAsync(session, [new ParcelRow(1, "AB")]));
        await RefusesAsync(async () => await session.ParcelCount());
        await RefusesAsync(async () => await session.ParcelOverview());
        await RefusesAsync(async () => await CodesAsync(session));
        await RefusesAsync(async () => await session.GetAsync<Parcel>(1));

        // Not a single SQL statement was sent to SQLite for any of the refused calls above.
        await Assert.That(log.Statements).IsEqualTo(0);

        await using (var transaction = await session.BeginTransactionAsync())
        {
            var before = log.Statements;

            await RefusesAsync(async () => await session.AddTwoParcelsAtomically(1, 2, "AB"));
            await RefusesAsync(async () => await session.AddTwoParcelsCheckpoint(1, 2, "AB"));

            await Assert.That(log.Statements).IsEqualTo(before);
        }

        await session.AddEmptySheet(1);
        await Assert.That(await session.GetAsync<Sheet>(1)).IsNotNull();
        await Assert.That(log.Statements).IsGreaterThan(0);
    }

    private static async Task RefusesAsync(Func<Task> run)
    {
        var refusal = await Assert.That(run).Throws<NotSupportedException>();

        await Assert.That(refusal!.Message).Contains(Property);
    }

    private static async Task<List<string>> CodesAsync(ISession session)
    {
        var codes = new List<string>();

        await foreach (var row in session.ParcelCodes())
        {
            codes.Add(row.Code);
        }

        return codes;
    }

    private static async Task<List<Parcel>> StreamedAsync(ISession session, List<ParcelRow> rows)
    {
        var items = new List<Parcel>();

        await foreach (var row in session.AddParcelsAtomically(rows))
        {
            items.Add(row);
        }

        return items;
    }

    private sealed class SqlLog : ILoggerFactory, ILogger
    {
        private int _statements;

        public int Statements => Volatile.Read(ref _statements);

        public ILogger CreateLogger(string categoryName) => this;

        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (formatter(state, exception).Length > 0)
            {
                Interlocked.Increment(ref _statements);
            }
        }

        public void Dispose() { }
    }
}
