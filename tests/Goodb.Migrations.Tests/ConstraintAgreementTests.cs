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
