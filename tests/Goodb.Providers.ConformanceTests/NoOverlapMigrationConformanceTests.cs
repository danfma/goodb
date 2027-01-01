using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
using Goodb.Migrations.Status;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 108: what a migration makes, changes and removes of a <c>postgres::no_overlap</c>, and what <c>adopt</c> and
/// <c>status</c> take for it.
/// </summary>
public sealed class NoOverlapMigrationConformanceTests
{
    private const string Bare = """
        create postgres::extension btree_gist
        create module hotel
        create entity Room { id: Int @primary }

        create entity Stay {
          id: Int @primary
          room: Room
          code: String
          starts: DateTime
          ends: DateTime?
          note: String?

          rules { check(starts < ends, name: "has_length") }
        }
        """;

    private const string Rule =
        "postgres::no_overlap(starts, ends, per: (room, code), where: note is null, name: \"one\")";

    private const string Added = "alter entity Stay { add " + Rule + " }";

    private const string Adopted = "alter entity Stay { adopt " + Rule + " }";

    private const string Rules =
        "SELECT conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE conrelid = 'hotel.stay'::regclass AND contype = 'x' ORDER BY 1";

    private const string Rows =
        "INSERT INTO hotel.room VALUES (1), (2); INSERT INTO hotel.stay (id, room_id, code, starts, ends) VALUES "
        + "(1, 1, 'a', '2027-01-01 10:00Z', '2027-01-01 12:00Z'), (2, 1, 'a', '2027-01-01 12:00Z', NULL), "
        + "(3, 2, 'a', '2027-01-01 10:00Z', '2027-01-01 12:00Z')";

    private const string Leaves = """
        create postgres::extension btree_gist
        create module hotel

        create entity Leave {
          id: Int @primary
          person: Int
          first_day: Date
          last_day: Date

          rules { check(first_day <= last_day) }
        }
        """;

    private const string OfDays =
        "postgres::no_overlap(first_day, last_day, per: person, name: \"one\")";

    private const string WithItsEnd =
        "postgres::no_overlap(first_day, last_day, per: person, includes_end: true, name: \"one\")";

    private const string RulesOfLeaves =
        "SELECT pg_get_constraintdef(oid) FROM pg_constraint "
        + "WHERE conrelid = 'hotel.leave'::regclass AND contype = 'x'";

    private const string MadeWithItsEnd =
        "EXCLUDE USING gist (person WITH =, daterange(first_day, last_day, '[]') WITH &&)";

    [Test]
    public async Task It_is_made_follows_its_names_and_goes()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        string[] texts =
        [
            Bare,
            "alter entity Stay { add postgres::no_overlap(starts, ends, per: room, where: note is null) }",
            "alter entity Stay { rename starts to begins; rename room to place; rename note to remark }",
            "rename entity Stay to Booking",
        ];

        await AppliesAsync(database, Bare);
        await database.ExecuteAsync(Rows);

        for (var count = 2; count <= texts.Length; count++)
        {
            await AppliesAsync(database, texts[..count]);

            await Assert
                .That((await IndexDrift.StatusAsync(database, texts[..count])).Standing)
                .IsEqualTo(Standing.UpToDate);
        }

        var ofBooking = Rules.Replace("hotel.stay", "hotel.booking", StringComparison.Ordinal);

        await Assert
            .That((await database.RowsAsync(ofBooking)).Single())
            .IsEqualTo(
                "booking_place_id_begins_ends_excl EXCLUDE USING gist (place_id WITH =, "
                    + "tstzrange(begins, ends) WITH &&) WHERE ((remark IS NULL))"
            );

        await AppliesAsync(
            database,
            [
                .. texts,
                "alter entity Booking { remove postgres::no_overlap(name: \"booking_place_id_begins_ends_excl\") }",
            ]
        );

        await Assert.That(await database.RowsAsync(ofBooking)).IsEmpty();
    }

    [Test]
    public async Task An_entity_is_created_with_it_and_another_type_takes_it_away_and_back()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        string[] texts =
        [
            Bare
                + "\ncreate entity Leave { id: Int @primary; first: LocalDateTime; back: LocalDateTime; rules { check(first < back); postgres::no_overlap(first, back) } }",
            """
                alter entity Leave {
                  remove postgres::no_overlap(name: "leave_first_back_excl")
                  remove check(name: "leave_check")
                  drop first
                  drop back
                  add first: Date?
                  add back: Date?
                  add check(first < back)
                  add postgres::no_overlap(first, back, where: first is not null)
                }
                """,
        ];

        foreach (var count in new[] { 1, 2 })
        {
            await AppliesAsync(database, texts[..count]);

            await Assert
                .That((await IndexDrift.StatusAsync(database, texts[..count])).Standing)
                .IsEqualTo(Standing.UpToDate);
        }

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'x'"
                )
            )
            .IsEquivalentTo([
                "EXCLUDE USING gist (daterange(first, back) WITH &&) WHERE ((first IS NOT NULL))",
            ]);
    }

    // As 'create' writes a change of type, with the SQL of a person.
    [Test]
    public async Task The_type_of_a_period_changes_while_the_rule_is_away()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        string[] texts =
        [
            Bare,
            Added,
            """
                module hotel
                alter entity Stay { remove postgres::no_overlap(name: "one") }
                declare {
                  alter entity Stay { alter starts: Date; alter ends: Date? }
                } run {
                  postgres::sql { ALTER TABLE hotel.stay ALTER starts TYPE date, ALTER ends TYPE date; }
                }
                alter entity Stay { add postgres::no_overlap(starts, ends, per: (room, code), where: note is null, name: "one") }
                """,
        ];

        await AppliesAsync(database, texts);

        await Assert
            .That((await database.RowsAsync(Rules)).Single())
            .Contains("daterange(starts, ends)");

        await Assert
            .That((await IndexDrift.StatusAsync(database, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    // A file by hand that says nothing of the rule: the database has none of it afterwards, whichever member goes.
    [Test]
    [Arguments("drop room")]
    [Arguments("keep room")]
    [Arguments("drop note")]
    [Arguments("remove check(name: \"has_length\"); drop ends")]
    [Arguments("remove check(name: \"has_length\"); keep starts")]
    public async Task A_member_of_it_goes(string change)
    {
        await using var database = await AppliedDatabase.CreateAsync();
        string[] texts = [Bare, Added, $"alter entity Stay {{ {change} }}"];
        await AppliesAsync(database, texts);

        await Assert.That(await database.RowsAsync(Rules)).IsEmpty();

        await Assert
            .That((await IndexDrift.StatusAsync(database, texts)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task Periods_that_overlap_already_refuse_it_and_the_query_lists_each_pair_once()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);

        await database.ExecuteAsync(
            Rows
                + ", (4, 1, 'a', '2028-01-01 00:00Z', NULL), (5, 1, 'b', '2028-01-01 00:00Z', NULL);"
                + "UPDATE hotel.stay SET note = 'out' WHERE id = 3;"
                + "INSERT INTO hotel.stay (id, room_id, code, starts, ends, note) SELECT 6, room_id, code, starts, ends, note FROM hotel.stay WHERE id = 3"
        );

        var refusal = (await ApplyAsync(database, Bare, Added)).Refusal!;

        await Assert.That(refusal.Code).IsEqualTo("ORM244");
        await Assert.That(refusal.Message).Contains("overlap");

        var start = refusal.Message.IndexOf("SELECT one.", StringComparison.Ordinal);
        var end = refusal.Message.IndexOf(';', start);

        await Assert.That(start).IsGreaterThan(0).Because(refusal.Message);

        // The query of the message as it is, and the first column of it is that of the row's place.
        var pairs = await database.RowsAsync(
            "SELECT count(*)::text FROM ("
                + refusal
                    .Message[start..end]
                    .Replace(
                        "SELECT one.*, other.*",
                        "SELECT one.id AS a, other.id AS b",
                        StringComparison.Ordinal
                    )
                + ") AS pairs WHERE (a, b) IN ((2, 4), (4, 2))"
        );

        await Assert.That(pairs.Single()).IsEqualTo("1");
        await database.ExecuteAsync(refusal.Message[start..end]);
        await Assert.That(await database.RowsAsync(Rules)).IsEmpty();
    }

    [Test]
    [Arguments(
        "EXCLUDE USING gist (tstzrange(starts, ends, '[)') WITH &&, code WITH =, room_id WITH =) WHERE (note IS NULL)",
        null
    )]
    [Arguments(
        "EXCLUDE USING gist (room_id WITH =, code WITH =, tstzrange(starts, ends, '[]') WITH &&) WHERE (note IS NULL)",
        "'[]'"
    )]
    [Arguments(
        "EXCLUDE USING gist (room_id WITH =, tstzrange(starts, ends) WITH &&) WHERE (note IS NULL)",
        "it is over (\"room_id\" WITH =, tstzrange(starts, ends) WITH &&), and not "
            + "(\"room_id\" WITH =, \"code\" WITH =, tstzrange(\"starts\", \"ends\") WITH &&)"
    )]
    [Arguments(
        "EXCLUDE USING gist (room_id WITH =, code WITH <>, tstzrange(starts, ends) WITH &&) WHERE (note IS NULL)",
        "\"code\" WITH <>"
    )]
    [Arguments(
        "EXCLUDE USING gist (room_id WITH =, code WITH =, tstzrange(starts, ends) WITH &&)",
        "it has no condition, and the declared one has"
    )]
    [Arguments(
        "EXCLUDE USING gist (room_id WITH =, code WITH =, tstzrange(starts, ends) WITH &&) WHERE (note IS NOT NULL)",
        "its condition is (note IS NOT NULL)"
    )]
    [Arguments(
        "EXCLUDE USING gist (room_id WITH =, code WITH =, tstzrange(starts, ends) WITH &&) WHERE (note IS NULL) DEFERRABLE",
        "it is deferrable"
    )]
    [Arguments("UNIQUE (code)", "no exclusion constraint")]
    public async Task What_a_block_of_SQL_made_is_adopted_when_it_is_the_same(
        string made,
        string? said
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var byHand = $"postgres::sql {{ ALTER TABLE hotel.stay ADD CONSTRAINT one {made}; }}";

        await AppliesAsync(database, Bare, byHand);

        var refusal = (await ApplyAsync(database, Bare, byHand, Adopted)).Refusal;

        if (said is not null)
        {
            await Assert.That(refusal?.Code).IsEqualTo("ORM575");
            await Assert.That(refusal?.Message).Contains(said);
            await Assert.That(refusal?.Message).DoesNotContain("the index");
            await Assert
                .That(refusal?.Message)
                .Contains(
                    said.StartsWith("its condition", StringComparison.Ordinal)
                        ? "make the constraint of the database again"
                        : "Write the constraint as the database has it"
                );

            return;
        }

        await Assert.That(refusal?.Message).IsNull();

        await Assert
            .That((await IndexDrift.StatusAsync(database, Bare, byHand, Adopted)).Standing)
            .IsEqualTo(Standing.UpToDate);
    }

    [Test]
    public async Task One_that_is_there_already_is_told_to_be_adopted()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);

        await database.ExecuteAsync(
            "ALTER TABLE hotel.stay ADD CONSTRAINT one EXCLUDE USING gist (room_id WITH =, code WITH =, "
                + "tstzrange(starts, ends) WITH &&) WHERE (note IS NULL)"
        );

        var refusal = (await ApplyAsync(database, Bare, Added)).Refusal;

        await Assert.That(refusal?.Message).Contains("if the database has this already");
        await Assert.That(refusal?.Message).Contains("'adopt' in place of 'add'");
    }

    [Test]
    public async Task A_condition_in_SQL_leaves_rows_out_and_is_compared()
    {
        const string rule =
            "postgres::no_overlap(starts, ends, per: room, where: \"note IS NULL OR note = 'x'\", language: \"sql\", "
            + "name: \"one\")";

        var added = $"module hotel; alter entity Stay {{ add {rule} }}";
        var adopted = $"module hotel; alter entity Stay {{ adopt {rule} }}";

        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare, added);

        await Assert
            .That((await database.RowsAsync(Rules)).Single())
            .Contains("WHERE (((note IS NULL) OR (note = 'x'::text)))");

        await Assert
            .That((await IndexDrift.StatusAsync(database, Bare, added)).Standing)
            .IsEqualTo(Standing.UpToDate);

        const string twice =
            "INSERT INTO hotel.room VALUES (1);"
            + "INSERT INTO hotel.stay (id, room_id, code, starts, ends, note) VALUES "
            + "(1, 1, 'a', '2026-01-01 00:00Z', '2026-01-03 00:00Z', {0}), "
            + "(2, 1, 'a', '2026-01-02 00:00Z', '2026-01-04 00:00Z', {0});";

        await Assert
            .That(async () => await database.ExecuteAsync(twice.Replace("{0}", "'x'")))
            .Throws<Npgsql.PostgresException>()
            .WithMessageContaining("23P01");

        await database.ExecuteAsync(twice.Replace("{0}", "'out'"));

        await using var other = await AppliedDatabase.CreateAsync();
        await AppliesAsync(other, Bare);

        await other.ExecuteAsync(
            "ALTER TABLE hotel.stay ADD CONSTRAINT one EXCLUDE USING gist (room_id WITH =, tstzrange(starts, ends) WITH &&) "
                + "WHERE (note IS NULL OR note = 'x')"
        );

        await AppliesAsync(other, Bare, adopted);
    }

    [Test]
    public async Task Script_says_that_nothing_compared_an_adopted_one()
    {
        var notes = Directory(Bare, Adopted).Sequence.Migrations[1].ScriptNotes;

        await Assert
            .That(string.Join('\n', notes))
            .Contains("the adopted constraint \"one\" is not compared with that of the database");

        await Assert.That(string.Join('\n', notes)).DoesNotContain("adopted index");
    }

    [Test]
    public async Task One_over_a_generated_column_is_another_one()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare);

        await database.ExecuteAsync(
            "ALTER TABLE hotel.stay ADD COLUMN held tstzrange GENERATED ALWAYS AS (tstzrange(starts, ends)) STORED;"
                + "ALTER TABLE hotel.stay ADD CONSTRAINT one EXCLUDE USING gist "
                + "(room_id WITH =, code WITH =, held WITH &&) WHERE (note IS NULL)"
        );

        var refusal = (await ApplyAsync(database, Bare, Adopted)).Refusal;

        await Assert.That(refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(refusal?.Message).Contains("\"held\" WITH &&");
        await Assert.That(refusal?.Message).Contains("tstzrange(\"starts\", \"ends\") WITH &&");
    }

    [Test]
    [Arguments("", "there is no such constraint")]
    [Arguments(
        "ALTER TABLE hotel.stay ADD CONSTRAINT one EXCLUDE USING gist (tstzrange(starts, ends) WITH &&) WHERE (note IS NULL);",
        "it is over (tstzrange(starts, ends) WITH &&)"
    )]
    [Arguments(
        "ALTER TABLE hotel.stay ADD CONSTRAINT one EXCLUDE USING gist (room_id WITH =, code WITH =, "
            + "tstzrange(starts, ends) WITH &&) WHERE (note IS NOT NULL);",
        "its condition is (note IS NOT NULL), and the declared one is (note IS NULL)"
    )]
    [Arguments(
        "ALTER TABLE hotel.stay ADD CONSTRAINT one EXCLUDE USING gist (room_id WITH =, code WITH =, "
            + "tstzrange(starts, ends) WITH &&) WHERE (note IS NULL) DEFERRABLE;",
        "it is deferrable"
    )]
    public async Task Status_says_what_differs_and_the_SQL_that_makes_it(
        string instead,
        string said
    )
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Bare, Added);

        await database.ExecuteAsync("ALTER TABLE hotel.stay DROP CONSTRAINT one;" + instead);

        var status = await IndexDrift.StatusAsync(database, Bare, Added);
        var message = string.Join('\n', status.Divergences.Select(x => x.Message));

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(message).Contains(said);

        await Assert
            .That(string.Join(", ", status.Divergences.Select(x => x.Code)))
            .IsEqualTo("ORM645");

        const string statement =
            "ALTER TABLE \"hotel\".\"stay\" ADD CONSTRAINT \"one\" EXCLUDE USING gist (\"room_id\" WITH =, "
            + "\"code\" WITH =, tstzrange(\"starts\", \"ends\") WITH &&) WHERE (\"note\" IS NULL);";

        await Assert.That(message).Contains(statement);

        if (instead.Length == 0)
        {
            await database.ExecuteAsync(statement);

            await Assert
                .That((await IndexDrift.StatusAsync(database, Bare, Added)).Standing)
                .IsEqualTo(Standing.UpToDate);
        }
    }

    [Test]
    public async Task One_with_its_end_is_made_and_another_without_it_takes_its_place()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        string[] texts =
        [
            Leaves,
            $"alter entity Leave {{ add {WithItsEnd} }}",
            $$"""
                alter entity Leave {
                  remove postgres::no_overlap(name: "one")
                  remove check(name: "leave_check")
                  add check(first_day < last_day)
                  add {{OfDays}}
                }
                """,
        ];

        string[] ranges =
        [
            "daterange(first_day, last_day, '[]'::text)",
            "daterange(first_day, last_day)",
        ];

        await AppliesAsync(database, Leaves);

        for (var count = 2; count <= texts.Length; count++)
        {
            await AppliesAsync(database, texts[..count]);

            await Assert
                .That((await database.RowsAsync(RulesOfLeaves)).Single())
                .IsEqualTo($"EXCLUDE USING gist (person WITH =, {ranges[count - 2]} WITH &&)");

            var status = await IndexDrift.StatusAsync(database, texts[..count]);

            await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(status.Warnings).IsEmpty();
        }
    }

    [Test]
    public async Task Periods_that_share_their_last_day_alone_refuse_it_and_are_listed()
    {
        await using var database = await AppliedDatabase.CreateAsync();
        await AppliesAsync(database, Leaves);

        await database.ExecuteAsync(
            "INSERT INTO hotel.leave VALUES (1, 1, '2027-01-10', '2027-01-12'), (2, 1, '2027-01-12', '2027-01-14'), "
                + "(3, 1, '2027-01-15', '2027-01-15')"
        );

        var refusal = (
            await ApplyAsync(database, Leaves, $"alter entity Leave {{ add {WithItsEnd} }}")
        ).Refusal!;

        await Assert.That(refusal.Code).IsEqualTo("ORM244");

        var start = refusal.Message.IndexOf("SELECT one.", StringComparison.Ordinal);
        await Assert.That(start).IsGreaterThan(0).Because(refusal.Message);

        var query = refusal
            .Message[start..refusal.Message.IndexOf(';', start)]
            .Replace("SELECT one.*, other.*", "SELECT one.id + other.id", StringComparison.Ordinal);

        await Assert
            .That(
                await database.RowsAsync($"SELECT string_agg(x::text, ',') FROM ({query}) AS p(x)")
            )
            .IsEquivalentTo(["3"]);
    }

    [Test]
    [Arguments(MadeWithItsEnd)]
    [Arguments(
        "EXCLUDE USING gist (daterange(first_day, last_day, '[]'::text) WITH &&, person WITH =)"
    )]
    public async Task A_block_of_SQL_that_includes_the_end_is_the_rule(string made)
    {
        await using var adopting = await AppliedDatabase.CreateAsync();
        string[] adopted = [Leaves, ByHand(made), $"alter entity Leave {{ adopt {WithItsEnd} }}"];
        await AppliesAsync(adopting, adopted);

        await using var changed = await AppliedDatabase.CreateAsync();
        var added = await ChangedByHandAsync(changed, Leaves, WithItsEnd, made);

        MigrationStatus[] said =
        [
            await IndexDrift.StatusAsync(adopting, adopted),
            await IndexDrift.StatusAsync(changed, added),
        ];

        foreach (var status in said)
        {
            await Assert.That(status.Standing).IsEqualTo(Standing.UpToDate);
            await Assert.That(status.Warnings).IsEmpty();
        }
    }

    [Test]
    [Arguments("<=", WithItsEnd, "daterange(first_day, last_day + 1)", "(last_day + 1)")]
    [Arguments("<=", WithItsEnd, "daterange(first_day, last_day, '[)')", "'[]'")]
    [Arguments("<=", WithItsEnd, "daterange(first_day, last_day)", "'[]'")]
    [Arguments("<=", WithItsEnd, "daterange(first_day, last_day, '(]')", "'(]'")]
    [Arguments("<", OfDays, "daterange(first_day, last_day, '[]')", "'[]'")]
    public async Task A_block_of_SQL_with_other_bounds_is_another_rule(
        string comparison,
        string rule,
        string range,
        string said
    )
    {
        var made = $"EXCLUDE USING gist (person WITH =, {range} WITH &&)";

        var leaves = Leaves.Replace(
            "first_day <= last_day",
            $"first_day {comparison} last_day",
            StringComparison.Ordinal
        );

        await using var adopting = await AppliedDatabase.CreateAsync();
        await AppliesAsync(adopting, leaves, ByHand(made));

        var refusal = (
            await ApplyAsync(
                adopting,
                leaves,
                ByHand(made),
                $"alter entity Leave {{ adopt {rule} }}"
            )
        ).Refusal;

        await Assert.That(refusal?.Code).IsEqualTo("ORM575");
        await Assert.That(refusal?.Message).Contains(said);

        await using var changed = await AppliedDatabase.CreateAsync();
        var added = await ChangedByHandAsync(changed, leaves, rule, made);
        var status = await IndexDrift.StatusAsync(changed, added);

        await Assert.That(status.Standing).IsEqualTo(Standing.Diverged);
        await Assert.That(status.Divergences.Single().Code).IsEqualTo("ORM645");
        await Assert.That(status.Divergences.Single().Message).Contains(said);
    }

    [Test]
    public async Task Baseline_warns_of_one_without_its_end_and_not_of_one_with_it()
    {
        string[] texts = [Leaves, $"alter entity Leave {{ add {WithItsEnd} }}"];

        foreach (var bounds in new[] { "'[]'", "'[)'" })
        {
            await using var database = await AppliedDatabase.CreateAsync();

            await database.ExecuteAsync(
                "CREATE EXTENSION btree_gist; CREATE SCHEMA hotel; CREATE TABLE hotel.leave (id integer PRIMARY KEY, "
                    + "person integer NOT NULL, first_day date NOT NULL, last_day date NOT NULL, "
                    + "CONSTRAINT leave_check CHECK (first_day <= last_day), CONSTRAINT one "
                    + MadeWithItsEnd.Replace("'[]'", bounds, StringComparison.Ordinal)
                    + ")"
            );

            var report = await new MigrationRecorder(
                Directory(texts),
                database.DataSource,
                AppliedDatabase.ToolVersion
            ).BaselineAsync(through: texts.Length);

            await Assert.That(report.Refusal?.Message).IsNull();

            await Assert
                .That(report.Notes.Count(x => x.Contains("\"one\"", StringComparison.Ordinal)))
                .IsEqualTo(bounds == "'[]'" ? 0 : 1)
                .Because(string.Join('\n', report.Notes));
        }
    }

    private static string ByHand(string made) =>
        $"postgres::sql {{ ALTER TABLE hotel.leave ADD CONSTRAINT one {made}; }}";

    // The migrations make the rule, and a person makes another constraint in its place.
    private static async Task<string[]> ChangedByHandAsync(
        AppliedDatabase database,
        string leaves,
        string rule,
        string made
    )
    {
        string[] added = [leaves, $"alter entity Leave {{ add {rule} }}"];
        await AppliesAsync(database, added);

        await database.ExecuteAsync(
            $"ALTER TABLE hotel.leave DROP CONSTRAINT one; ALTER TABLE hotel.leave ADD CONSTRAINT one {made}"
        );

        return added;
    }

    private static async Task<ApplyReport> ApplyAsync(
        AppliedDatabase database,
        params string[] texts
    ) =>
        await new MigrationApplier(database.DataSource, AppliedDatabase.ToolVersion).ApplyAsync(
            Directory(texts),
            allowDestructive: true
        );

    private static async Task AppliesAsync(AppliedDatabase database, params string[] texts) =>
        await Assert.That((await ApplyAsync(database, texts)).Refusal?.Message).IsNull();
}
