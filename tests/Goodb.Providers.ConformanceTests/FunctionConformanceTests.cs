using System.Data.Common;
using Goodb.Abstractions.Sessions;
using Goodb.Provider.Sqlite;
using Goodb.Providers.ConformanceTests.Schema.Routines;
using Microsoft.Data.Sqlite;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Functions of the database (042): PostgreSQL has them by <c>CREATE FUNCTION</c>, and SQLite by the registration that
/// the program gives each connection.
/// </summary>
public sealed class FunctionConformanceTests
{
    private const string HostileName = "goodb\"(x); DROP SCHEMA routines CASCADE; --";

    private static readonly string[] PostgresFunctions =
    [
        "CREATE FUNCTION public.goodb_fold(value text) RETURNS text LANGUAGE sql AS 'SELECT lower(value)'",
        "CREATE FUNCTION goodb_small(value smallint) RETURNS smallint LANGUAGE sql AS 'SELECT value'",
        "CREATE FUNCTION goodb_length(value text) RETURNS integer LANGUAGE sql AS 'SELECT length(value)'",
        "CREATE FUNCTION goodb_initials(value text) RETURNS text LANGUAGE sql STRICT AS 'SELECT upper(left(value, 1))'",
        "CREATE FUNCTION goodb_joined(value text[]) RETURNS text LANGUAGE sql AS $$ SELECT array_to_string(value, '+') $$",
        "CREATE FUNCTION goodb_words(value text) RETURNS integer LANGUAGE sql AS $$ SELECT cardinality(string_to_array(value, ' ')) $$",
        "CREATE SEQUENCE goodb_numbers",
        "CREATE FUNCTION goodb_next(seq text) RETURNS bigint LANGUAGE sql AS $$ SELECT nextval(seq::regclass) $$",
        "CREATE FUNCTION goodb_twice(value text) RETURNS text LANGUAGE sql AS 'SELECT value || value'",
        "CREATE FUNCTION \"goodb\"\"(x); DROP SCHEMA routines CASCADE; --\"(value text) RETURNS text LANGUAGE sql AS 'SELECT value'",
    ];

    private static readonly string[] PostgresTypes =
    [
        "text",
        "smallint",
        "integer",
        "bigint",
        "real",
        "double precision",
        "numeric",
        "boolean",
        "uuid",
        "timestamptz",
        "timestamp",
        "date",
        "time",
        "jsonb",
        "json",
    ];

    private static readonly string[] ExpectedRows =
    [
        "1|ada lovelace|A|ada lovelace|x+y|2|12",
        "3|ada lovelace|-|ada lovelace||2|12",
    ];

    [Test]
    public async Task A_call_is_computed_in_every_place_an_expression_stands()
    {
        var (postgres, sqlite) = await ObserveBoth(async session =>
        {
            await session.AddPerson(1, "Ada Lovelace", "augusta", 3, ["x", "y"]);
            await session.AddPerson(2, "Grace Brewster Hopper", "amazing", 5, ["z"]);
            await session.AddWithoutNickname(3, "ada lovelace", 1, []);

            var found = await session.ByFoldedName("ADA LOVELACE").ToListAsync();
            var shaped = await session.Shaped().ToListAsync();
            var joined = await session.LetAndJoin(2).ToListAsync();
            var summed = await session.WordsUpTo(2).ToListAsync();
            var bare = await session.WithoutInitials().ToListAsync();
            var derived = await session.SmallOfDerived().ToListAsync();
            var given = await session.JoinedGiven(["x", "y"]).ToListAsync();

            return
            [
                .. found.Select(x =>
                    $"{x.Id}|{x.Folded}|{x.Initials ?? "-"}|{x.Both}|{x.Tags}|{x.Literal}|{x.Doubled}"
                ),
                .. shaped.Select(x => $"shaped {x.Id} {x.Words}"),
                .. joined.Select(x => $"joined {x.Id} {x.Words} {x.Again}"),
                .. summed.Select(x => $"summed {x.Total} {x.Most}"),
                .. bare.Select(x => $"bare {x.Id} {x.Label}"),
                .. given.Select(x => $"given {x.Id}"),
                .. derived.Select(x => $"derived {x.Id} {x.Length}"),
            ];
        });

        string[] expected =
        [
            .. ExpectedRows,
            "shaped 1 2",
            "shaped 2 3",
            "shaped 3 2",
            "joined 2 3 4",
            "joined 1 2 3",
            "joined 3 2 3",
            "summed 5 grace brewster hopper",
            "bare 3 -",
            "given 1",
            "derived 1 12",
            "derived 2 21",
            "derived 3 12",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_call_is_computed_in_what_a_mutation_writes_and_filters_by()
    {
        var (postgres, sqlite) = await ObserveBoth(async session =>
        {
            await session.AddPerson(1, "Ada", "augusta", 3, []);
            await session.AddPerson(2, "Grace", "amazing", 5, []);
            var changed = await session.Refold(1, " King");
            var removed = await session.RemoveFolded("GRACE");
            var left = await session.ByFoldedName("ada king").ToListAsync();

            return
            [
                $"changed {changed}",
                $"removed {removed}",
                .. left.Select(x => $"{x.Id} {x.Folded} {x.Doubled}"),
            ];
        });

        string[] expected = ["changed 1", "removed 1", "1 ada king 8"];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_query_without_from_gives_one_row_of_calls()
    {
        var (postgres, sqlite) = await ObserveBoth(async session =>
        {
            var first = await session.NextOf("goodb_numbers").ToListAsync();
            var second = await session.NextAndFolded("goodb_numbers").ToListAsync();
            var twice = await session.FromAnotherModule("Ab").ToListAsync();

            return
            [
                .. first.Select(x => $"{x}"),
                .. second.Select(x => $"{x.Number} {x.Name} {x.Words}"),
                .. twice,
            ];
        });

        string[] expected = ["1", "2 goodb_numbers 1", "abab"];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    public async Task A_value_of_every_type_reaches_the_function_of_its_type()
    {
        var instant = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var wallClock = new DateTime(2026, 6, 7, 8, 9, 10);
        var key = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        var (postgres, sqlite) = await ObserveBoth(async session =>
        {
            var scalars = await session
                .SameScalars("it's", 'c', 200, 3, 4, 5_000_000_000, true, key)
                .SingleAsync();

            var fractions = await session.SameFractions(1.5f, 2.25, 3.75m, 7).SingleAsync();

            var moments = await session
                .SameMoments(
                    instant,
                    wallClock,
                    new DateOnly(2026, 1, 2),
                    new TimeOnly(3, 4),
                    "[1]",
                    "[1,  2]"
                )
                .SingleAsync();

            return
            [
                FormattableString.Invariant($"{scalars}"),
                FormattableString.Invariant(
                    $"{fractions.Single} {fractions.Double} {fractions.Exact} {fractions.WidenedLong} {fractions.WidenedExact} {fractions.Literal}"
                ),
                $"{moments.Instant == instant} {moments.Instant?.Kind} {moments.WallClock == wallClock}",
                FormattableString.Invariant($"{moments.Date:O} {moments.Time:O}"),
                $"{moments.Json} {moments.Exact}",
            ];
        });

        string[] expected =
        [
            $"SameScalarsResult {{ Text = it's, Letter = c, Tiny = 200, Short = 3, Whole = 4, Long = 5000000000, Flag = True, Key = {key} }}",
            "1.5 2.25 3.75 7 7 1.5",
            "True Utc True",
            "2026-01-02 03:04:00.0000000",
            "[1] [1,  2]",
        ];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    // The quote and the statements in the name are part of the name, and in the values of the parameters nothing is
    // read at all.
    [Test]
    public async Task A_name_is_an_identifier_and_never_text_of_the_statement()
    {
        var (postgres, sqlite) = await ObserveBoth(async session =>
        {
            const string value = "'); DROP TABLE routines.person; --";
            await session.AddWithoutNickname(1, value, 1, []);

            var called = await session.AskHostile(value).ToListAsync();
            var filtered = await session.HostileInWhere(value).ToListAsync();

            return [.. called, .. filtered.Select(x => $"{x.Id}")];
        });

        string[] expected = ["'); DROP TABLE routines.person; --", "1"];

        await Assert.That(postgres).IsEquivalentTo(expected);
        await Assert.That(sqlite).IsEquivalentTo(expected);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("sqlite")]
    public async Task A_function_that_the_database_does_not_have_is_its_error(string provider)
    {
        await using var database = await FunctionDatabase.CreateAsync(provider);
        await using var session = await database.Factory.OpenSessionAsync();

        var error = await Assert
            .That(async () => await session.AskMissing("x").ToListAsync())
            .Throws<DbException>();

        await Assert.That(error!.Message).Contains("goodb_missing");
    }

    [Test]
    public async Task A_database_without_a_name_refuses_the_unit_when_it_is_called()
    {
        await using var database = await FunctionDatabase.CreateAsync("sqlite");
        await using var session = await database.Factory.OpenSessionAsync();

        var error = await Assert
            .That(async () => await session.AskPostgresOnly("x").ToListAsync())
            .Throws<NotSupportedException>();

        await Assert.That(error!.Message).Contains("'postgres_only' has no name for sqlite");
    }

    [Test]
    public async Task The_database_that_has_the_name_runs_the_unit()
    {
        await using var database = await FunctionDatabase.CreateAsync("postgres");
        await using var session = await database.Factory.OpenSessionAsync();

        var answer = await session.AskPostgresOnly("ABC").ToListAsync();

        await Assert.That(answer).IsEquivalentTo(["abc"]);
    }

    private static async Task<(
        IReadOnlyList<string> Postgres,
        IReadOnlyList<string> Sqlite
    )> ObserveBoth(Func<ISession, Task<IReadOnlyList<string>>> scenario)
    {
        var answers = new List<IReadOnlyList<string>>();

        foreach (var provider in new[] { "postgres", "sqlite" })
        {
            await using var database = await FunctionDatabase.CreateAsync(provider);
            await using var session = await database.Factory.OpenSessionAsync();
            answers.Add(await scenario(session));
        }

        return (answers[0], answers[1]);
    }

    // The tables of the harness, and the functions that goodb does not create.
    private sealed class FunctionDatabase : IAsyncDisposable
    {
        private readonly ProviderHarness _harness;
        private readonly ISessionFactory? _registering;

        private FunctionDatabase(ProviderHarness harness, ISessionFactory? registering)
        {
            _harness = harness;
            _registering = registering;
        }

        public ISessionFactory Factory => _registering ?? _harness.Factory;

        public static async Task<FunctionDatabase> CreateAsync(string provider)
        {
            var harness = await ProviderHarness.CreateAsync(provider);

            if (provider == "sqlite")
            {
                return new FunctionDatabase(
                    harness,
                    GoodbSqlite.CreateSessionFactory(
                        harness.ConnectionString,
                        new SqliteOptions { ConfigureConnection = Register() }
                    )
                );
            }

            foreach (var function in PostgresFunctions)
            {
                await harness.ExecuteAsync(function);
            }

            foreach (var type in PostgresTypes)
            {
                await harness.ExecuteAsync(
                    $"CREATE FUNCTION goodb_same(value {type}) RETURNS {type} LANGUAGE sql AS 'SELECT value'"
                );
            }

            return new FunctionDatabase(harness, registering: null);
        }

        public async ValueTask DisposeAsync()
        {
            if (_registering is not null)
            {
                await _registering.DisposeAsync();
            }

            await _harness.DisposeAsync();
        }

        // One counter for the database, as a sequence is one.
        private static Action<SqliteConnection> Register()
        {
            var next = 0L;

            return connection =>
            {
                connection.CreateFunction("goodb_fold", (string value) => value.ToLowerInvariant());
                connection.CreateFunction("goodb_small", (short value) => value);
                connection.CreateFunction("goodb_length", (string value) => (short)value.Length);

                connection.CreateFunction(
                    "goodb_initials",
                    (string? value) => value?[..1].ToUpperInvariant()
                );

                connection.CreateFunction(
                    "goodb_joined",
                    (string value) =>
                        string.Join(
                            '+',
                            System.Text.Json.JsonSerializer.Deserialize<string[]>(value)!
                        )
                );

                connection.CreateFunction("goodb_words", (string value) => value.Split(' ').Length);

                connection.CreateFunction(
                    "goodb_next",
                    (string _) => Interlocked.Increment(ref next)
                );

                connection.CreateFunction("goodb_twice", (string value) => value + value);
                connection.CreateFunction(HostileName, (string value) => value);
                connection.CreateFunction("goodb_same", (object? value) => value);
            };
        }
    }
}
