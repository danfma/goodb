using Goodb.Abstractions.Migrations;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>A primary key is the same key however the schema says it, and changing it is migrated.</summary>
public sealed class KeyMigrationConformanceTests
{
    private const string Keys =
        "SELECT conrelid::regclass::text || ' ' || conname || ' ' || pg_get_constraintdef(oid) "
        + "FROM pg_constraint WHERE connamespace = 'app'::regnamespace ORDER BY 1";

    [Test]
    public async Task A_key_moved_between_member_and_entity_is_no_change()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: true));
        await database.ApplyAsync();

        var moved = database.Capture(Member(inline: false, Key("member_pkey", "id")));
        var back = database.Capture(Member(inline: true));

        await Assert.That(moved.Created).IsFalse();
        await Assert.That(moved.Unsupported).IsEmpty();
        await Assert.That(back.Created).IsFalse();
    }

    [Test]
    public async Task A_key_is_added_and_removed()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: false));
        await database.ApplyAsync();

        var added = database.Capture(Member(inline: true));
        await database.ApplyAsync();
        var keyed = await database.QueryAsync(Keys);
        var removed = database.Capture(Member(inline: false));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(added.Unsupported).IsEmpty();
        await Assert.That(added.Migration!.IsDestructive).IsFalse();
        await Assert.That(keyed).IsEquivalentTo(["app.member member_pkey PRIMARY KEY (id)"]);
        await Assert.That(removed.Migration!.IsDestructive).IsTrue();
        await Assert.That(result.Refusal).IsNull();
        await Assert.That(await database.QueryAsync(Keys)).IsEmpty();
    }

    [Test]
    public async Task A_key_of_a_table_with_a_long_name_is_removed_under_the_name_the_database_gave_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        var table = "membership_invitation_approval_history_entry_table_of_the_members";
        database.Capture(Table(table, true));
        await database.ApplyAsync();

        database.Capture(Table(table, false));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();
        await Assert.That(await database.QueryAsync(Keys)).IsEmpty();
    }

    [Test]
    public async Task A_renamed_key_keeps_the_foreign_keys_that_refer_to_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Referred(Key("member_pkey", "id")));
        await database.ApplyAsync();

        var renamed = database.Capture(Referred(Key("member_identity", "id")));
        var result = await database.ApplyAsync();

        await Assert.That(renamed.Migration!.IsDestructive).IsFalse();
        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.card card_member_id_fkey FOREIGN KEY (member_id) REFERENCES app.member(id)",
                "app.member member_identity PRIMARY KEY (id)",
            ]);
    }

    // PostgreSQL keeps one index for a unique constraint that says what the key says.
    [Test]
    public async Task A_unique_constraint_that_repeats_the_key_adds_nothing()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: true));
        await database.ApplyAsync();

        var captured = database.Capture(Member(inline: true, Unique("member_id_key", "id")));

        await Assert.That(captured.Created).IsFalse();
        await Assert.That(captured.Unsupported).IsEmpty();
    }

    [Test]
    public async Task A_key_moves_to_a_new_column()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: true));
        await database.ApplyAsync();

        database.Capture(
            new(
                1,
                ["app"],
                [
                    new TableSnapshot(
                        "app",
                        "member",
                        [new ColumnSnapshot("code", "Int", true, true, null)],
                        []
                    ),
                ]
            )
        );

        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo(["app.member member_pkey PRIMARY KEY (code)"]);
    }

    // Each takes the name the other gives up.
    [Test]
    public async Task Two_keys_exchange_their_names()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Pair("first_identity", "second_identity"));
        await database.ApplyAsync();

        database.Capture(Pair("second_identity", "first_identity"));
        var result = await database.ApplyAsync();

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.card second_identity PRIMARY KEY (id)",
                "app.member first_identity PRIMARY KEY (id)",
            ]);
    }

    // An earlier version wrote a unique constraint over the columns of the key too. PostgreSQL keeps one constraint
    // for both, under the name of the unique one, unless it was added after the table, and then there are two.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_key_beside_a_unique_constraint_that_repeats_it_is_moved(bool both)
    {
        await using var database = await RepeatedKey(both);
        database.Capture(MovedToCode());

        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo(["app.member member_pkey PRIMARY KEY (code)"]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_key_takes_the_name_of_the_unique_constraint_that_repeated_it(bool both)
    {
        await using var database = await RepeatedKey(both);
        var captured = database.Capture(Member(inline: false, Key("member_id_key", "id")));

        var result = await database.ApplyAsync();

        await Assert.That(captured.Migration!.IsDestructive).IsFalse();
        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo(["app.member member_id_key PRIMARY KEY (id)"]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task The_first_of_two_unique_constraints_over_the_same_columns_is_removed(
        bool both
    )
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: false, Unique("first", "id"), Unique("second", "id")));
        await database.ApplyAsync();

        if (both)
        {
            await database.QueryAsync("ALTER TABLE app.member ADD CONSTRAINT second UNIQUE (id)");
        }

        database.Capture(Member(inline: false, Unique("second", "id")));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo(["app.member second UNIQUE (id)"]);
    }

    // The database has the second as a constraint of its own, and a foreign key of another tool depends on it.
    [Test]
    public async Task The_second_of_two_unique_constraints_stays_where_a_foreign_key_depends_on_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: false, Unique("first", "id"), Unique("second", "id")));
        await database.ApplyAsync();

        await database.QueryAsync(
            "ALTER TABLE app.member DROP CONSTRAINT first;"
                + "ALTER TABLE app.member ADD CONSTRAINT second UNIQUE (id);"
                + "CREATE TABLE app.card (member_id integer CONSTRAINT card_member REFERENCES app.member (id));"
                + "ALTER TABLE app.member ADD CONSTRAINT first UNIQUE (id)"
        );

        database.Capture(Member(inline: false, Unique("second", "id")));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.card card_member FOREIGN KEY (member_id) REFERENCES app.member(id)",
                "app.member second UNIQUE (id)",
            ]);
    }

    // PostgreSQL gave the key of one table the name of its unique constraint, as the key of another has its own.
    [Test]
    public async Task A_key_takes_its_name_back_after_another_table_gives_it_up()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Repeating("member_pkey", "id"));
        await database.ApplyAsync();

        database.Capture(Repeating("card_pkey", "code"));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.card card_pkey PRIMARY KEY (id)",
                "app.member member_id_key UNIQUE (code)",
                "app.member member_pkey PRIMARY KEY (id)",
            ]);
    }

    // PostgreSQL holds the long name cut to 63 bytes, which is the name the other constraint takes.
    [Test]
    public async Task A_long_name_steps_aside_for_the_constraint_that_takes_what_is_left_of_it()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        var cut = new string('n', 63);
        database.Capture(Uniques(card: "card_pkey", member: cut + "_member_id_key"));
        await database.ApplyAsync();

        database.Capture(Uniques(card: cut, member: "member_id_key"));
        var result = await database.ApplyAsync();

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                $"app.card {cut} PRIMARY KEY (id)",
                "app.member member_id_key UNIQUE (id)",
            ]);
    }

    // The database has both, so the long name cannot be changed to the other.
    [Test]
    public async Task A_long_name_goes_when_the_constraint_that_repeated_it_stays()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        var first = new string('n', 63) + "_member_id_key";
        database.Capture(Member(inline: false, Unique(first, "id"), Unique("second", "id")));
        await database.ApplyAsync();
        await database.QueryAsync("ALTER TABLE app.member ADD CONSTRAINT second UNIQUE (id)");

        database.Capture(Member(inline: false, Unique("second", "id")));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo(["app.member second UNIQUE (id)"]);
    }

    // PostgreSQL gave the key the name of the unique constraint that repeated it, which another constraint now takes.
    [Test]
    public async Task A_key_gives_up_the_name_that_a_long_one_is_changed_to()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        var @long = new string('n', 63) + "_member_code_key";
        database.Capture(Coded(Unique("taken", "id"), Unique(@long, "code")));
        await database.ApplyAsync();

        database.Capture(Coded(Unique("taken", "code")));
        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.member member_pkey PRIMARY KEY (id)",
                "app.member taken UNIQUE (code)",
            ]);
    }

    // A foreign key added when the unique constraint was there first depends on it, and it then has to stay.
    [Test]
    public async Task A_key_is_renamed_where_a_foreign_key_depends_on_the_repeated_constraint()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(ReferredWithUnique(Key("member_pkey", "id")));
        await database.ApplyAsync();

        await database.QueryAsync(
            "ALTER TABLE app.card DROP CONSTRAINT card_member_id_fkey;"
                + "ALTER TABLE app.member DROP CONSTRAINT IF EXISTS member_id_key, "
                + "DROP CONSTRAINT IF EXISTS member_pkey;"
                + "ALTER TABLE app.member ADD CONSTRAINT member_id_key UNIQUE (id);"
                + "ALTER TABLE app.member ADD CONSTRAINT member_pkey PRIMARY KEY (id);"
                + "ALTER TABLE app.card ADD CONSTRAINT card_member_id_fkey "
                + "FOREIGN KEY (member_id) REFERENCES app.member (id)"
        );

        database.Capture(ReferredWithUnique(Key("member_identity", "id")));
        var result = await database.ApplyAsync();

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.card card_member_id_fkey FOREIGN KEY (member_id) REFERENCES app.member(id)",
                "app.member member_id_key UNIQUE (id)",
                "app.member member_identity PRIMARY KEY (id)",
            ]);
    }

    // The name of a repeated constraint, which the key may have taken, goes to other columns.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_repeated_unique_constraint_moves_to_another_column(bool both)
    {
        await using var database = await RepeatedKey(both);
        database.Capture(
            new(
                1,
                ["app"],
                [
                    new TableSnapshot(
                        "app",
                        "member",
                        [
                            new ColumnSnapshot("id", "Int", true, true, null),
                            new ColumnSnapshot("code", "Int", true, false, null),
                        ],
                        [Unique("member_id_key", "code")]
                    ),
                ]
            )
        );

        var result = await database.ApplyAsync(allowDestructive: true);

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.member member_id_key UNIQUE (code)",
                "app.member member_pkey PRIMARY KEY (id)",
            ]);
    }

    private static SchemaSnapshot ReferredWithUnique(ConstraintSnapshot key)
    {
        var referred = Referred(key);

        return referred with
        {
            Tables =
            [
                .. referred.Tables.Select(x =>
                    x.Name == "member"
                        ? x with
                        {
                            Constraints = [key, Unique("member_id_key", "id")],
                        }
                        : x
                ),
            ],
        };
    }

    // The table as PostgreSQL makes it at once, or with the unique constraint added later.
    private static async Task<MigratedDatabase> RepeatedKey(bool both)
    {
        var database = await MigratedDatabase.CreateAsync();
        database.Capture(Member(inline: true, Unique("member_id_key", "id")));
        await database.ApplyAsync();

        if (both)
        {
            await database.QueryAsync(
                "ALTER TABLE app.member DROP CONSTRAINT IF EXISTS member_id_key, "
                    + "ADD CONSTRAINT member_pkey PRIMARY KEY (id), ADD CONSTRAINT member_id_key UNIQUE (id)"
            );
        }

        return database;
    }

    private static SchemaSnapshot MovedToCode() =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [
                        new ColumnSnapshot("id", "Int", true, false, null),
                        new ColumnSnapshot("code", "Int", true, true, null),
                    ],
                    []
                ),
            ]
        );

    // As above, over names that db("…") gave, one with a dot and capital letters.
    [Test]
    public async Task Tables_named_by_the_schema_exchange_the_names_of_their_keys()
    {
        await using var database = await MigratedDatabase.CreateAsync();
        database.Capture(Named("first_identity", "second_identity"));
        await database.ApplyAsync();

        database.Capture(Named("second_identity", "first_identity"));
        var result = await database.ApplyAsync();

        await Assert.That(result.Refusal).IsNull();

        await Assert
            .That(await database.QueryAsync(Keys))
            .IsEquivalentTo([
                "app.\"Card.Items\" second_identity PRIMARY KEY (id)",
                "app.\"Member.List\" first_identity PRIMARY KEY (id)",
            ]);
    }

    private static SchemaSnapshot Named(string card, string member) =>
        new(
            1,
            ["app"],
            [
                Keyed("Card.Items", card) with
                {
                    IsNameExplicit = true,
                },
                Keyed("Member.List", member) with
                {
                    IsNameExplicit = true,
                },
            ]
        );

    private static SchemaSnapshot Uniques(string card, string member) =>
        new(
            1,
            ["app"],
            [
                Keyed("card", card),
                new TableSnapshot(
                    "app",
                    "member",
                    [new ColumnSnapshot("id", "Int", true, false, null)],
                    [Unique(member, "id")]
                ),
            ]
        );

    private static SchemaSnapshot Repeating(string cardKey, string uniqueColumn)
    {
        var member = Coded(Unique("member_id_key", uniqueColumn));

        return member with
        {
            Tables = [Keyed("card", cardKey), .. member.Tables],
        };
    }

    private static SchemaSnapshot Coded(params ConstraintSnapshot[] constraints) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [
                        new ColumnSnapshot("id", "Int", true, true, null),
                        new ColumnSnapshot("code", "Int", true, false, null),
                    ],
                    constraints
                ),
            ]
        );

    private static SchemaSnapshot Pair(string card, string member) =>
        new(1, ["app"], [Keyed("card", card), Keyed("member", member)]);

    private static TableSnapshot Keyed(string table, string key) =>
        new("app", table, [new ColumnSnapshot("id", "Int", true, false, null)], [Key(key, "id")]);

    private static ConstraintSnapshot Key(string name, string column) =>
        new(ConstraintSnapshotKind.PrimaryKey, name, [column], null);

    private static ConstraintSnapshot Unique(string name, string column) =>
        new(ConstraintSnapshotKind.Unique, name, [column], null);

    private static SchemaSnapshot Member(bool inline, params ConstraintSnapshot[] constraints) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "member",
                    [new ColumnSnapshot("id", "Int", true, inline, null)],
                    constraints
                ),
            ]
        );

    private static SchemaSnapshot Table(string name, bool keyed) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    name,
                    [new ColumnSnapshot("id", "Int", true, keyed, null)],
                    []
                ),
            ]
        );

    private static SchemaSnapshot Referred(ConstraintSnapshot key) =>
        new(
            1,
            ["app"],
            [
                new TableSnapshot(
                    "app",
                    "card",
                    [new ColumnSnapshot("member_id", "Int", true, false, null)],
                    [
                        new ConstraintSnapshot(
                            ConstraintSnapshotKind.ForeignKey,
                            "card_member_id_fkey",
                            ["member_id"],
                            null
                        )
                        {
                            References = new("app", "member", "id"),
                        },
                    ]
                ),
                new TableSnapshot(
                    "app",
                    "member",
                    [new ColumnSnapshot("id", "Int", true, false, null)],
                    [key]
                ),
            ]
        );
}
