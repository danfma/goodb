using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Recording;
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
    private static readonly Lazy<string> Converter = new(BuildConverter);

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

    [Test]
    public async Task Kept_database_from_old_form_removes_converted_check_on_both_databases()
    {
        const string oldFirst = """
            create module shop;

            create @check(price > 0) entity Item {
              id: Int @primary;
              price: Int;
            }

            create @table("goods") @check(weight > 0) entity Parcel {
              id: Int @primary;
              weight: Int;
            }
            """;

        const string removeChecks = """
            alter entity shop.Item {
              alter price: Int;
            }

            alter entity shop.Parcel {
              alter weight: Int;
            }
            """;

        var (exitCode, convertedFirst, output) = ConvertFile("0001_m1.goml", oldFirst);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).DoesNotContain("left");

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        // Both databases were created by the old form, whose entity-level checks were named item_check and goods_check.
        await postgres.ExecuteAsync(
            """
            CREATE SCHEMA "shop";
            CREATE TABLE "shop"."item" ("id" integer NOT NULL PRIMARY KEY, "price" integer NOT NULL, CONSTRAINT "item_check" CHECK ("price" > 0));
            CREATE TABLE "shop"."goods" ("id" integer NOT NULL PRIMARY KEY, "weight" integer NOT NULL, CONSTRAINT "goods_check" CHECK ("weight" > 0));
            """
        );

        await sqlite.ExecuteAsync(
            """
            CREATE TABLE "shop.item" ("id" INTEGER NOT NULL PRIMARY KEY, "price" INTEGER NOT NULL, CONSTRAINT "item_check" CHECK ("price" > 0));
            CREATE TABLE "goods" ("id" INTEGER NOT NULL PRIMARY KEY, "weight" INTEGER NOT NULL, CONSTRAINT "goods_check" CHECK ("weight" > 0));
            """
        );

        await Assert
            .That(async () =>
                await postgres.ExecuteAsync("INSERT INTO shop.item (id, price) VALUES (1, 0)")
            )
            .Throws<Exception>();

        await Assert
            .That(async () =>
                await sqlite.ExecuteAsync("INSERT INTO \"shop.item\" (id, price) VALUES (1, 0)")
            )
            .Throws<Exception>();

        // Reconcile the kept databases with the converted migration, as after lock + mark --forget/--applied.
        var markedPg = await new MigrationRecorder(
            Directory(("m1", convertedFirst)),
            postgres.DataSource,
            "1"
        ).MarkAppliedAsync("0001_m1");

        await Assert.That(markedPg.Refusal?.Message).IsNull();

        var markedSqlite = await new MigrationRecorder(
            SqliteDirectory(("m1", convertedFirst)),
            sqlite.DataSource,
            "1"
        ).MarkAppliedAsync("0001_m1");

        await Assert.That(markedSqlite.Refusal?.Message).IsNull();

        // Removing the checks on the kept databases must succeed on both PostgreSQL and SQLite.
        var appliedPg = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", convertedFirst), ("m2", removeChecks)),
            allowDestructive: true
        );

        await Assert.That(appliedPg.Refusal?.Message).IsNull();

        var appliedSqlite = await sqlite.ApplyAsync(
            SqliteDirectory(("m1", convertedFirst), ("m2", removeChecks))
        );

        await Assert.That(appliedSqlite.Refusal?.Message).IsNull();

        await postgres.ExecuteAsync(
            "INSERT INTO shop.item (id, price) VALUES (1, 0); "
                + "INSERT INTO shop.goods (id, weight) VALUES (1, 0);"
        );

        await sqlite.ExecuteAsync(
            "INSERT INTO \"shop.item\" (id, price) VALUES (1, 0); "
                + "INSERT INTO \"goods\" (id, weight) VALUES (1, 0);"
        );
    }

    [Test]
    public async Task Inherited_member_check_has_one_name_in_schema_and_migration_on_both_databases()
    {
        const string firstSchema = """
            module shop;

            trait Priced {
              price: Int;
            }

            entity Item extending Priced {
              id: Int @primary;

              rules {
                check(price > 0);
              }
            }

            @table("goods")
            entity Parcel extending Priced {
              id: Int @primary;

              rules {
                check(price > 0);
              }
            }
            """;

        const string secondSchema = """
            module shop;

            trait Priced {
              price: Int;
            }

            entity Item extending Priced {
              id: Int @primary;
            }

            @table("goods")
            entity Parcel extending Priced {
              id: Int @primary;
            }
            """;

        using var project = new AuthoredProject();
        var first = project.Create(firstSchema);

        await Assert.That(first).Contains("rules {");
        await Assert.That(first).Contains("check(price > 0);");
        await Assert.That(first).DoesNotContain("@check(price > 0)");
        await Assert.That(project.Create(firstSchema)).IsEqualTo(string.Empty);

        await using var postgres = await AppliedDatabase.CreateAsync();
        await using var sqlite = SqliteAppliedDatabase.Create();

        var appliedFirst = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", first))
        );

        await Assert.That(appliedFirst.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(first);

        await using var fromSchema = await CreatedAsync(
            Directory(("m1", first)).Directory.Replayed.Final
        );

        await Assert
            .That(
                await DifferenceAsync(
                    fromSchema,
                    Directory(("m1", first)).Directory.Replayed.Final,
                    postgres.ConnectionString
                )
            )
            .IsEqualTo(string.Empty);

        await Assert.That(await sqlite.DifferenceAsync(first)).IsEqualTo(string.Empty);

        var second = project.Create(secondSchema);

        await Assert.That(second).Contains("remove check(name: \"item_check\");");
        await Assert.That(second).Contains("remove check(name: \"goods_check\");");
        await Assert.That(project.Create(secondSchema)).IsEqualTo(string.Empty);

        var appliedSecond = await new MigrationApplier(postgres.DataSource, "1").ApplyAsync(
            Directory(("m1", first), ("m2", second)),
            allowDestructive: true
        );

        await Assert.That(appliedSecond.Refusal?.Message).IsNull();
        await sqlite.AppliesAsync(first, second);

        await postgres.ExecuteAsync(
            "INSERT INTO shop.item (id, price) VALUES (1, 0); "
                + "INSERT INTO shop.goods (id, price) VALUES (1, 0);"
        );

        await sqlite.ExecuteAsync(
            "INSERT INTO \"shop.item\" (id, price) VALUES (1, 0); "
                + "INSERT INTO \"goods\" (id, price) VALUES (1, 0);"
        );
    }

    private static (int ExitCode, string Converted, string Output) ConvertFile(
        string name,
        string text
    )
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("goodb-convert-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, text);

            var start = new ProcessStartInfo("dotnet", [Converter.Value, file])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode is not (0 or 1))
            {
                throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
            }

            return (process.ExitCode, File.ReadAllText(file), output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string BuildConverter()
    {
        var output = Path.Combine(AppContext.BaseDirectory, "convert-annotations");

        var start = new ProcessStartInfo(
            "dotnet",
            ["build", ConverterScript(), "--output", output, "--disable-build-servers"]
        )
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0
            ? Path.Combine(output, "convert-annotations.dll")
            : throw new InvalidOperationException(said + error.GetAwaiter().GetResult());
    }

    private static string ConverterScript([CallerFilePath] string here = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(here)!,
                "../../tooling/convert-annotations/convert-annotations.cs"
            )
        );
}
