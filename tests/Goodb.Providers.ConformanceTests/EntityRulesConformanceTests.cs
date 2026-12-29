using System;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Providers.ConformanceTests.LanguageMigrations;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 085: <c>@unique</c> on a to-one reference (single-column and composite-key) and migrations written with
/// <c>rules</c> blocks and unprefixed <c>alter entity</c> rules, on PostgreSQL and SQLite.
/// </summary>
public sealed class EntityRulesConformanceTests
{
    private const string FirstSchema = """
        module clinic;

        entity Patient {
          id: Int @primary;
        }

        entity Room {
          wing: Int;
          number: Int;

          rules {
            primary(wing, number);
          }
        }

        entity Badge {
          id: Int @primary;
          patient: Patient @unique;
          room: Room? @unique(name: "badge_room_key");
          code: String @index;
          starts_at: Int;
          ends_at: Int;

          rules {
            check(starts_at < ends_at);
            index(code, starts_at desc);
          }
        }
        """;

    private const string SecondSchema = """
        module clinic;

        entity Patient {
          id: Int @primary;
        }

        entity Room {
          wing: Int;
          number: Int;

          rules {
            primary(wing, number);
          }
        }

        entity Badge {
          id: Int @primary;
          patient: Patient;
          room: Room? @unique(name: "badge_room_key");
          code: String @index;
          starts_at: Int;
          ends_at: Int;

          rules {
            unique(patient, starts_at);
            check(starts_at <= ends_at);
          }
        }
        """;

    [Test]
    public async Task Unique_on_a_to_one_reference_and_rules_roundtrip_on_both_databases()
    {
        using var project = new AuthoredProject();
        var first = project.Create(FirstSchema);

        await Assert.That(first).Contains("patient: Patient @unique;");
        await Assert.That(first).Contains("room: Room? @unique(name: \"badge_room_key\");");
        await Assert.That(first).Contains("rules {");
        await Assert.That(first).Contains("check(starts_at < ends_at);");
        await Assert.That(first).Contains("index(code, starts_at desc);");
        await Assert.That(project.Create(FirstSchema)).IsEqualTo(string.Empty);

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var appliedFirst = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", first))
        );

        await Assert.That(appliedFirst.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(first);

        await postgres.ExecuteAsync(
            "INSERT INTO clinic.patient (id) VALUES (1), (2); "
                + "INSERT INTO clinic.room (wing, number) VALUES (1, 10), (1, 20);"
        );
        await sqlite.ExecuteAsync(
            "INSERT INTO \"clinic.patient\" (id) VALUES (1), (2); "
                + "INSERT INTO \"clinic.room\" (wing, number) VALUES (1, 10), (1, 20);"
        );

        // First row with a unique single-column reference and unique composite-key reference succeeds.
        await postgres.ExecuteAsync(
            "INSERT INTO clinic.badge (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                + "VALUES (1, 1, 1, 10, 'a', 1, 5)"
        );
        await sqlite.ExecuteAsync(
            "INSERT INTO \"clinic.badge\" (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                + "VALUES (1, 1, 1, 10, 'a', 1, 5)"
        );

        // Duplicate to-one reference is rejected on both PostgreSQL and SQLite.
        await Assert
            .That(async () =>
                await postgres.ExecuteAsync(
                    "INSERT INTO clinic.badge (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                        + "VALUES (2, 1, NULL, NULL, 'b', 1, 5)"
                )
            )
            .Throws<Exception>();

        await Assert
            .That(async () =>
                await sqlite.ExecuteAsync(
                    "INSERT INTO \"clinic.badge\" (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                        + "VALUES (2, 1, NULL, NULL, 'b', 1, 5)"
                )
            )
            .Throws<Exception>();

        // Duplicate composite-key to-one reference is rejected on both PostgreSQL and SQLite.
        await Assert
            .That(async () =>
                await postgres.ExecuteAsync(
                    "INSERT INTO clinic.badge (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                        + "VALUES (3, 2, 1, 10, 'c', 1, 5)"
                )
            )
            .Throws<Exception>();

        await Assert
            .That(async () =>
                await sqlite.ExecuteAsync(
                    "INSERT INTO \"clinic.badge\" (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                        + "VALUES (3, 2, 1, 10, 'c', 1, 5)"
                )
            )
            .Throws<Exception>();

        // Second migration drops single-ref unique and index, replaces check, adds composite unique.
        var second = project.Create(SecondSchema);

        await Assert.That(second).Contains("remove unique(patient);");
        await Assert.That(second).Contains("add unique(patient, starts_at);");
        await Assert.That(second).Contains("remove index(name: \"badge_code_starts_at_idx\");");
        await Assert.That(project.Create(SecondSchema)).IsEqualTo(string.Empty);

        var appliedSecond = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", first), ("m2", second))
        );

        await Assert.That(appliedSecond.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(first, second);

        // After removing @unique on patient, the same patient can now hold a second badge at another time.
        await postgres.ExecuteAsync(
            "INSERT INTO clinic.badge (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                + "VALUES (4, 1, NULL, NULL, 'd', 6, 6)"
        );
        await sqlite.ExecuteAsync(
            "INSERT INTO \"clinic.badge\" (id, patient_id, room_wing, room_number, code, starts_at, ends_at) "
                + "VALUES (4, 1, NULL, NULL, 'd', 6, 6)"
        );
    }
}
