using Goodb.Migrations.Applying;
using Goodb.Migrations.Applying.PostgreSql;
using Goodb.Migrations.Applying.Sqlite;
using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests;

/// <summary>Unit tests for <see cref="ConstraintAgreement"/> and SQLite lexical check-name reading.</summary>
public sealed class ConstraintAgreementTests
{
    private const string Schema = """
        create module app
        create entity Room {
          id: Int @primary
        }
        create entity Booking {
          tenant_id: Int
          seq: Int
          room: Room
          day: String
          kind: String @one_of("standard", "vip")
          rules {
            primary(tenant_id, seq)
            unique(room, day)
          }
        }
        """;

    private const string AgesSchema = """
        create module app
        create entity Person {
          id: Int @primary
          age: Int @min(0) @max(150)
          size: Int @min(0, name: "size_floor")
          rules { check(age < size, name: "age_under_size") }
        }
        """;

    [Test]
    public async Task Primary_key_and_unique_match_by_ordered_columns_under_any_name()
    {
        var table = TableOf(Schema, "booking");

        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint("custom_pk", ["tenant_id", "seq"]),
            Uniques: [new FoundKeyConstraint("custom_uq", ["room_id", "day"])],
            Checks: [new FoundCheck("booking_kind_oneof")],
            ForeignKeys:
            [
                new FoundForeignKey(
                    "custom_fk",
                    new TableRef("app", "room"),
                    [new ForeignKeyColumn("room_id", "id")],
                    DatabaseReferentialAction.NoAction,
                    []
                ),
            ]
        );

        var review = ConstraintAgreement.Compare(
            [new InspectedTable(table, actual)],
            new PostgreSqlConstraintDialect("public")
        );

        await Assert.That(review.Constraints.Missing).IsEmpty();
        await Assert.That(review.Constraints.Warnings).IsEmpty();
        await Assert.That(review.ForeignKeys.Mismatched).IsEmpty();
        await Assert.That(review.ForeignKeys.Warnings).IsEmpty();
    }

    [Test]
    public async Task Primary_key_and_unique_require_columns_in_the_same_order_and_drop_conflicting_names()
    {
        var table = TableOf(Schema, "booking");

        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint("booking_pkey", ["seq", "tenant_id"]),
            Uniques: [new FoundKeyConstraint("booking_room_id_day_key", ["day", "room_id"])],
            Checks: [new FoundCheck("booking_kind_oneof")],
            ForeignKeys:
            [
                new FoundForeignKey(
                    "booking_room_id_fkey",
                    new TableRef("app", "room"),
                    [new ForeignKeyColumn("room_id", "id")],
                    DatabaseReferentialAction.NoAction,
                    []
                ),
            ]
        );

        var review = ConstraintAgreement.Compare(
            [new InspectedTable(table, actual)],
            new PostgreSqlConstraintDialect("public")
        );

        await Assert.That(review.Constraints.Missing.Count).IsEqualTo(2);

        await Assert
            .That(review.Constraints.Missing[0])
            .Contains("primary key over \"tenant_id\", \"seq\"")
            .And.Contains(
                "ALTER TABLE \"app\".\"booking\" DROP CONSTRAINT \"booking_pkey\", "
                    + "ADD CONSTRAINT \"booking_pkey\" PRIMARY KEY (\"tenant_id\", \"seq\");"
            );

        await Assert
            .That(review.Constraints.Missing[1])
            .Contains("unique constraint over \"room_id\", \"day\"")
            .And.Contains(
                "ALTER TABLE \"app\".\"booking\" DROP CONSTRAINT \"booking_room_id_day_key\", "
                    + "ADD CONSTRAINT \"booking_room_id_day_key\" UNIQUE (\"room_id\", \"day\");"
            );
    }

    [Test]
    public async Task Missing_check_message_explains_another_name_and_how_to_pin_with_name()
    {
        var table = TableOf(Schema, "booking");

        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint("booking_pkey", ["tenant_id", "seq"]),
            Uniques: [new FoundKeyConstraint("booking_room_id_day_key", ["room_id", "day"])],
            Checks: [new FoundCheck("other_kind_check")],
            ForeignKeys:
            [
                new FoundForeignKey(
                    "booking_room_id_fkey",
                    new TableRef("app", "room"),
                    [new ForeignKeyColumn("room_id", "id")],
                    DatabaseReferentialAction.NoAction,
                    []
                ),
            ]
        );

        var review = ConstraintAgreement.Compare(
            [new InspectedTable(table, actual)],
            new PostgreSqlConstraintDialect("public")
        );

        await Assert
            .That(review.Constraints.Missing.Single())
            .Contains("\"booking_kind_oneof\"")
            .And.Contains("another name")
            .And.Contains("name:")
            .And.Contains(
                "ALTER TABLE \"app\".\"booking\" ADD CONSTRAINT \"booking_kind_oneof\" CHECK"
            );
    }

    [Test]
    public async Task A_check_of_another_name_over_the_same_column_is_told_with_its_rename()
    {
        var missing = MissingOf(
            AgesSchema,
            "person",
            Over("person_age_min", "age"),
            Over("person_age_check", "age"),
            Over("size_floor", "size"),
            Over("age_under_size", "age", "size")
        );

        await Assert
            .That(missing.Single())
            .IsEqualTo(
                "\"app\".\"person\" has no check constraint named \"person_age_max\". The database has \"person_age_check\" "
                    + "over \"age\", which no declaration names. Goodb does not compare the conditions, so compare them. "
                    + "Where one says the same, rename it, which reads no row. "
                    + "Run: ALTER TABLE \"app\".\"person\" RENAME CONSTRAINT \"person_age_check\" TO \"person_age_max\"; "
                    + "A check that the schema declares on the member, and not on a scalar, can take the name of the "
                    + "database with 'name:' instead. Where none says the same, add the check. "
                    + "Run: ALTER TABLE \"app\".\"person\" ADD CONSTRAINT \"person_age_max\" CHECK (\"age\" <= 150);"
            );
    }

    [Test]
    public async Task Each_check_that_may_be_the_missing_one_is_told_with_its_rename()
    {
        var missing = MissingOf(
            AgesSchema,
            "person",
            Over("person_age_check", "age"),
            Over("person_age_check1", "age"),
            Over("size_floor", "size"),
            Over("age_under_size", "age", "size")
        );

        await Assert.That(missing).Count().IsEqualTo(2);

        foreach (var (message, name) in missing.Zip(["person_age_min", "person_age_max"]))
        {
            await Assert
                .That(message)
                .Contains(
                    "The database has \"person_age_check\", \"person_age_check1\" over \"age\""
                )
                .And.Contains(
                    "rename it, which reads no row. "
                        + $"Run: ALTER TABLE \"app\".\"person\" RENAME CONSTRAINT \"person_age_check\" TO \"{name}\"; or "
                        + $"Run: ALTER TABLE \"app\".\"person\" RENAME CONSTRAINT \"person_age_check1\" TO \"{name}\"; A check"
                );
        }
    }

    // One over other columns, or over more of them, is another check; so is one that a declaration names.
    [Test]
    public async Task A_check_over_other_columns_is_not_told_as_the_missing_one()
    {
        var missing = MissingOf(
            AgesSchema,
            "person",
            Over("person_age_min", "age"),
            Over("size_floor", "size"),
            Over("person_size_check", "size"),
            Over("person_check", "size", "age"),
            Over("person_check1")
        );

        await Assert.That(missing).Count().IsEqualTo(2);
        await Assert.That(string.Join('\n', missing)).DoesNotContain("RENAME CONSTRAINT");
    }

    [Test]
    public async Task PostgreSql_long_check_and_column_names_over_63_bytes_are_normalized()
    {
        var longName = new string('c', 70);

        var schema =
            "create module app\n"
            + $"create entity Note {{ id: Int @primary; score: Int @min(0, name: \"{longName}\") }}";

        var table = TableOf(schema, "note");
        var truncated = ConstraintNames.AsStored(longName);

        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint("note_pkey", ["id"]),
            Uniques: [],
            Checks: [new FoundCheck(truncated)],
            ForeignKeys: []
        );

        var review = ConstraintAgreement.Compare(
            [new InspectedTable(table, actual)],
            new PostgreSqlConstraintDialect("public")
        );

        await Assert.That(review.Constraints.Missing).IsEmpty();
    }

    [Test]
    public async Task Not_valid_check_and_foreign_key_produce_warnings_with_validate_command()
    {
        var table = TableOf(Schema, "booking");

        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint("booking_pkey", ["tenant_id", "seq"]),
            Uniques: [new FoundKeyConstraint("booking_room_id_day_key", ["room_id", "day"])],
            Checks: [new FoundCheck("booking_kind_oneof", IsValid: false)],
            ForeignKeys:
            [
                new FoundForeignKey(
                    "fk_unvalidated",
                    new TableRef("app", "room"),
                    [new ForeignKeyColumn("room_id", "id")],
                    DatabaseReferentialAction.NoAction,
                    [],
                    IsValid: false
                ),
            ]
        );

        var review = ConstraintAgreement.Compare(
            [new InspectedTable(table, actual)],
            new PostgreSqlConstraintDialect("public")
        );

        await Assert.That(review.Constraints.Missing).IsEmpty();
        await Assert.That(review.Constraints.Warnings.Count).IsEqualTo(2);

        await Assert
            .That(review.Constraints.Warnings[0])
            .Contains("NOT VALID")
            .And.Contains("VALIDATE CONSTRAINT \"booking_kind_oneof\"");

        await Assert
            .That(review.Constraints.Warnings[1])
            .Contains("NOT VALID")
            .And.Contains("VALIDATE CONSTRAINT \"fk_unvalidated\"");
    }

    [Test]
    public async Task Not_valid_foreign_key_with_mismatched_delete_rule_reports_only_delete_rule_mismatch()
    {
        const string cascadeSchema = """
            create module app
            create entity Account { id: Int @primary }
            create entity Contract {
              id: Int @primary
              account: Account @when_deleted(delete)
            }
            """;

        var table = TableOf(cascadeSchema, "contract");

        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint("contract_pkey", ["id"]),
            Uniques: [],
            Checks: [],
            ForeignKeys:
            [
                new FoundForeignKey(
                    "contract_account_id_fkey",
                    new TableRef("app", "account"),
                    [new ForeignKeyColumn("account_id", "id")],
                    DatabaseReferentialAction.NoAction,
                    [],
                    IsValid: false
                ),
            ]
        );

        var review = ConstraintAgreement.Compare(
            [new InspectedTable(table, actual)],
            new PostgreSqlConstraintDialect("public")
        );

        await Assert.That(review.Constraints.Missing).IsEmpty();
        await Assert.That(review.Constraints.Warnings).IsEmpty();
        await Assert.That(review.ForeignKeys.Mismatched.Single()).Contains("ON DELETE CASCADE");
    }

    [Test]
    public async Task Sqlite_table_definition_extracts_only_real_check_names_ignoring_comments_and_literals()
    {
        const string sql = """
            CREATE TABLE "app.item" (
              "id" INTEGER NOT NULL PRIMARY KEY,
              -- CONSTRAINT "comment_check" CHECK (id > 0)
              "note" TEXT NOT NULL DEFAULT 'CONSTRAINT "literal_check" CHECK (id > 0)',
              /* CONSTRAINT "block_comment_check" CHECK (id > 0) */
              "amount" INTEGER NOT NULL CONSTRAINT "Column_Check" CHECK ("amount" > 0),
              CONSTRAINT "table_check" CHECK ("note" <> '')
            )
            """;

        var checkNames = SqliteTableDefinition
            .Of(sql)
            .Rules.Where(x => x.Kind == SqliteRuleKind.Check && x.Name is not null)
            .Select(x => x.Name!)
            .ToList();

        await Assert.That(checkNames).IsEquivalentTo(["column_check", "table_check"]);
    }

    private static FoundCheck Over(string name, params string[] columns) =>
        new(name) { Columns = columns };

    private static IReadOnlyList<string> MissingOf(
        string schema,
        string table,
        params FoundCheck[] checks
    )
    {
        var actual = new FoundTableConstraints(
            PrimaryKey: new FoundKeyConstraint($"{table}_pkey", ["id"]),
            Uniques: [],
            Checks: checks,
            ForeignKeys: []
        );

        return ConstraintAgreement
            .Compare(
                [new InspectedTable(TableOf(schema, table), actual)],
                new PostgreSqlConstraintDialect("public")
            )
            .Constraints.Missing;
    }

    private static PhysicalTable TableOf(string migrationText, string tableName)
    {
        var directory = ReadableDirectory
            .From([
                new MigrationDirectoryFile("migrations/0001_init.goml", migrationText),
                new MigrationDirectoryFile(
                    "migrations/migrations.lock",
                    $"goodb-migrations 1 naming=snake_case\ninit {MigrationHash.Of(migrationText).Value} 1\n"
                ),
            ])
            .Directory!;

        var state = directory.Replayed.Final;

        return PhysicalLowering
            .TablesOf(state, [], NamingConvention.SnakeCase, earlier: [])
            .Single(x => x.Table.Name == tableName);
    }
}
