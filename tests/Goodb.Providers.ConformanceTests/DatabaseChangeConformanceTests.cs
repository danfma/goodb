using Goodb.Migrations.Changes;
using Goodb.Migrations.Changes.PostgreSql;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Schema;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 031, piece G: each operation on PostgreSQL gives the catalog that the target schema gives when it is created at
/// once, and the rows that were there survive with their values.
/// </summary>
public sealed class DatabaseChangeConformanceTests
{
    [Test]
    public async Task New_tables_and_keys_that_refer_to_each_other()
    {
        var before = LoweredSchema.Of("module app; entity Tag { id: Int @primary; }");

        var after = LoweredSchema.Of(
            "module app; entity Tag { id: Int @primary; }",
            """
            module team;
            entity Team { id: Long @primary @generated; name: String @unique; lead: Member?; }
            entity Member { id: Int @primary; team: Team; age: Int? @check(age >= 0); }
            """
        );

        await using var database = await ChangedDatabase.CreateAsync(before);

        await database.RunAsync([
            new CreateSchema("team"),
            Created(after, "Team"),
            Created(after, "Member"),
            new AddForeignKey(after.Table("Team"), after.ForeignKey("Team", "lead_id")),
            new AddForeignKey(after.Table("Member"), after.ForeignKey("Member", "team_id")),
        ]);

        await database.ShouldBeAsync(after);
    }

    // A database that cannot add a key to a table that is there gives it with the table; PostgreSQL takes that too.
    [Test]
    public async Task A_table_is_created_with_the_foreign_keys_that_it_is_given()
    {
        var before = LoweredSchema.Of("module app; entity Tag { id: Int @primary; }");

        var after = LoweredSchema.Of(
            "module app; entity Tag { id: Int @primary; } entity Item { id: Int @primary; tag: Tag; up: Item?; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(before);

        await database.RunAsync(new CreateTable(after.Entity("Item")));

        await database.ShouldBeAsync(after);
    }

    [Test]
    public async Task A_table_and_its_schema_are_dropped_without_cascade()
    {
        var before = LoweredSchema.Of(
            "module app; entity Tag { id: Int @primary; }",
            "module old; entity Gone { id: Int @primary; } entity Kept { id: Int @primary; gone: Gone?; }"
        );

        var after = LoweredSchema.Of("module app; entity Tag { id: Int @primary; }");
        await using var database = await ChangedDatabase.CreateAsync(before);

        // What refers to a table, or is in a schema, is never taken with it.
        var (_, referred) = await database.RefusedAsync(new DropTable(before.Table("Gone")));
        var (_, occupied) = await database.RefusedAsync(new DropSchema("old"));

        await Assert.That(referred.SqlState).IsEqualTo("2BP01");
        await Assert.That(occupied.SqlState).IsEqualTo("2BP01");

        await database.RunAsync(
            new DropTable(before.Table("Kept")),
            new DropTable(before.Table("Gone")),
            new DropSchema("old")
        );

        await database.ShouldBeAsync(after);
    }

    [Test]
    public async Task A_renamed_table_takes_the_derived_names_with_it_and_not_the_written_ones()
    {
        var before = LoweredSchema.Of(Schema("Customer"));
        var after = LoweredSchema.Of(Schema("Client"));
        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.owner VALUES (1)");
        await database.ExecuteAsync("INSERT INTO app.customer VALUES (7, 'a@b', 30, 3, 1)");

        await database.RunAsync([
            new RenameTable(before.Table("Customer"), "client"),
            .. DerivedNames.Between([
                new RenamedTable(
                    before.Entity("Customer"),
                    after.Entity("Client"),
                    new Dictionary<string, string>()
                ),
            ]),
        ]);

        await database.ShouldBeAsync(after);

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.client"))
            .IsEquivalentTo(["7|a@b|30|3|1"]);

        static string Schema(string name) =>
            $$"""
                module app;
                entity Owner { id: Int @primary; }
                                entity {{name}} {
                  id: Int @primary;
                  mail: String @unique;
                  age: Int @min(0);
                  rank: Int @max(10, name: "ceiling");
                  parent: Owner?;

                  rules {
                    unique(mail, age);
                    check(age >= rank);
                  }
                }
                """;
    }

    [Test]
    public async Task A_renamed_column_takes_the_derived_names_with_it()
    {
        var before = LoweredSchema.Of(Schema("@column(\"mail\")", "@column(\"boss_id\")"));
        var after = LoweredSchema.Of(Schema("@column(\"email\")", "@column(\"chief_id\")"));
        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.customer VALUES (1, 'it''s \"mail\"', NULL)");

        await database.RunAsync([
            new RenameColumn(before.Table("Customer"), "mail", "email"),
            new RenameColumn(before.Table("Customer"), "boss_id", "chief_id"),
            .. DerivedNames.Between([
                new RenamedTable(
                    before.Entity("Customer"),
                    after.Entity("Customer"),
                    new Dictionary<string, string> { ["mail"] = "email", ["boss_id"] = "chief_id" }
                ),
            ]),
        ]);

        await database.ShouldBeAsync(after);

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.customer"))
            .IsEquivalentTo(["1|it's \"mail\"|~"]);

        static string Schema(string mail, string boss) =>
            $$"""
                module app;
                entity Customer {
                  id: Int @primary;
                  mail: String {{mail}} @unique @check(mail != "\"mail\"");
                  boss: Customer? {{boss}};
                }
                """;
    }

    [Test]
    public async Task Constraint_names_that_are_exchanged_go_through_a_name_aside()
    {
        var before = LoweredSchema.Of(Schema("one", "two"));
        var after = LoweredSchema.Of(Schema("two", "one"));
        await using var database = await ChangedDatabase.CreateAsync(before);

        var changes = DerivedNames.Between([
            new RenamedTable(
                before.Entity("Item"),
                after.Entity("Item"),
                new Dictionary<string, string>()
            ),
        ]);

        await database.RunAsync([.. changes]);

        await database.ShouldBeAsync(after);
        await Assert.That(changes.Count).IsEqualTo(3);

        static string Schema(string first, string second) =>
            $$"""
                module app;
                entity Item {
                  id: Int @primary;
                  a: Int @unique(name: "{{first}}");
                  b: Int @unique(name: "{{second}}");
                }
                """;
    }

    [Test]
    public async Task A_table_moves_to_another_schema_with_all_it_holds()
    {
        var before = LoweredSchema.Of(
            "module app; entity Owner { id: Long @primary @generated; name: String @unique; } "
                + "entity Pet { id: Int @primary; owner: Owner; }"
        );

        var after = LoweredSchema.Of(
            "module app; @table(\"owner\", schema: \"people\") entity Owner { id: Long @primary @generated; "
                + "name: String @unique; } entity Pet { id: Int @primary; owner: Owner; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.owner (name) VALUES ('Ana')");
        await database.ExecuteAsync("INSERT INTO app.pet VALUES (1, 1)");

        await database.RunAsync(
            new CreateSchema("people"),
            new MoveTable(before.Table("Owner"), "people")
        );

        await database.ShouldBeAsync(after);

        await Assert
            .That(await database.RowsAsync("SELECT id, name FROM people.owner"))
            .IsEquivalentTo(["1|Ana"]);
    }

    [Test]
    public async Task A_schema_is_renamed()
    {
        var before = LoweredSchema.Of("module sales; entity Order { id: Int @primary; }");
        var after = LoweredSchema.Of("module commerce; entity Order { id: Int @primary; }");
        await using var database = await ChangedDatabase.CreateAsync(before);

        await database.RunAsync(new RenameSchema("sales", "commerce"));

        await database.ShouldBeAsync(after);
    }

    [Test]
    public async Task Columns_are_added_to_rows_that_are_there()
    {
        var before = LoweredSchema.Of("module app; entity Item { id: Int @primary; }");

        var after = LoweredSchema.Of(
            """
            module app;
            entity Item {
              id: Int @primary;
              filled: String;
              status: String @default("open");
              level: Int @default(5);
              note: String?;
              other: String?;
              seen: DateTime @default(std::now());
              version: Int @concurrency;
              code: String? @unique @max_length(3);
            }
            """
        );

        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.item VALUES (1), (2)");
        var table = before.Table("Item");

        await database.RunAsync(
            new AddColumn(table, after.Column("Item", "filled"), ColumnLiteral.From("'x'")),
            new AddColumn(table, after.Column("Item", "status")),
            // A value of their own for the rows that are there, and the default for new ones.
            new AddColumn(table, after.Column("Item", "level"), ColumnLiteral.From("1")),
            new AddColumn(table, after.Column("Item", "note")),
            new AddColumn(table, after.Column("Item", "other"), ColumnLiteral.From("'y'")),
            new AddColumn(table, after.Column("Item", "seen")),
            new AddColumn(table, after.Column("Item", "version")),
            new AddColumn(table, after.Column("Item", "code")),
            new AddConstraint(table, after.Constraint("Item", "item_code_key")),
            new AddConstraint(table, after.Constraint("Item", "item_code_maxlen"))
        );

        await database.ShouldBeAsync(after);

        await database.ExecuteAsync("INSERT INTO app.item (id, filled) VALUES (3, 'z')");

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT id, filled, status, level, note, other, version, seen IS NOT NULL FROM app.item ORDER BY id"
                )
            )
            .IsEquivalentTo([
                "1|x|open|1|~|y|0|True",
                "2|x|open|1|~|y|0|True",
                "3|z|open|5|~|~|0|True",
            ]);
    }

    // The empty collection is the default of the column, so the rows that are there need no value (037).
    [Test]
    public async Task A_collection_of_values_is_added_to_a_table_with_rows()
    {
        var before = LoweredSchema.Of("module app; entity Item { id: Int @primary; }");

        var after = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; tags: Set<String>; titles: Map<String, String>; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.item VALUES (1)");
        var table = before.Table("Item");

        await database.RunAsync(
            new AddColumn(table, after.Column("Item", "tags")),
            new AddColumn(table, after.Column("Item", "titles"))
        );

        await database.ShouldBeAsync(after);

        await Assert
            .That(await database.RowsAsync("SELECT tags::text, titles::text FROM app.item"))
            .IsEquivalentTo(["{}|{}"]);
    }

    [Test]
    public async Task A_required_column_without_a_value_is_refused_by_rows()
    {
        var before = LoweredSchema.Of("module app; entity Item { id: Int @primary; }");

        var after = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; phone: String; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(before);
        await database.ExecuteAsync("INSERT INTO app.item VALUES (1)");
        var add = new AddColumn(before.Table("Item"), after.Column("Item", "phone"));

        var (statement, failure) = await database.RefusedAsync(add);

        await Assert.That(failure.SqlState).IsEqualTo(statement.Refusal!.SqlState);
        await Assert.That(await database.RowsAsync(statement.Refusal.Query)).IsEquivalentTo(["1"]);

        await database.ExecuteAsync("DELETE FROM app.item");
        await database.RunAsync(add);
        await database.ShouldBeAsync(after);
    }

    [Test]
    public async Task A_column_becomes_required_once_its_rows_are_filled_and_optional_again()
    {
        var optional = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; phone: String?; }"
        );

        var required = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; phone: String; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(optional);
        await database.ExecuteAsync("INSERT INTO app.item VALUES (1, NULL), (2, '5')");
        var table = optional.Table("Item");

        var (statement, failure) = await database.RefusedAsync(new RequireColumn(table, "phone"));

        await Assert.That(failure.SqlState).IsEqualTo(statement.Refusal!.SqlState);

        await Assert
            .That(await database.RowsAsync(statement.Refusal.Query))
            .IsEquivalentTo(["1|~"]);

        await database.RunAsync(new RequireColumn(table, "phone", ColumnLiteral.From("''")));
        await database.ShouldBeAsync(required);

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.item ORDER BY id"))
            .IsEquivalentTo(["1|", "2|5"]);

        await database.RunAsync(new MakeColumnOptional(table, "phone"));
        await database.ShouldBeAsync(optional);
    }

    [Test]
    public async Task Types_widen_with_their_checks_and_numbering()
    {
        var before = LoweredSchema.Of(
            Schema("Int", "Byte", "Short", "Int", "Float", "Char", "Int", "Long")
        );

        var after = LoweredSchema.Of(
            Schema("Long", "Short", "Int", "Long", "Double", "String", "Decimal", "Decimal")
        );

        await using var database = await ChangedDatabase.CreateAsync(before);

        await database.ExecuteAsync(
            "INSERT INTO app.item (a, b, c, d, e, f, g) VALUES (1, 2, 3, 1.5, 'x', 4, 5)"
        );

        var table = before.Table("Item");
        var columns = new[] { "id", "a", "b", "c", "d", "e", "f", "g" };

        await database.RunAsync([
            .. columns.Select(x => new ChangeColumnType(
                table,
                before.Column("Item", x),
                after.Column("Item", x)
            )),
        ]);

        await database.ShouldBeAsync(after);

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.item"))
            .IsEquivalentTo(["1|1|2|3|1.5|x|4|5"]);

        static string Schema(params string[] types) =>
            $$"""
                module app;
                entity Item {
                  id: {{types[0]}} @primary @generated;
                  a: {{types[1]}} @min(0);
                  b: {{types[2]}};
                  c: {{types[3]}} @default(7);
                  d: {{types[4]}};
                  e: {{types[5]}};
                  f: {{types[6]}} @max(100);
                  g: {{types[7]}};
                }
                """;
    }

    [Test]
    [Arguments("Int", "Short")]
    [Arguments("Byte", "Decimal")]
    [Arguments("String", "Int")]
    [Arguments("Float", "Decimal")]
    [Arguments("Long", "Long")]
    public async Task Any_other_change_of_type_is_not_an_operation(string from, string to)
    {
        var schema = LoweredSchema.Of(
            $"module app; entity Item {{ id: Int @primary; a: {from}; b: {to}; }}"
        );

        await Assert
            .That(() =>
                new ChangeColumnType(
                    schema.Table("Item"),
                    schema.Column("Item", "a"),
                    schema.Column("Item", "b") with
                    {
                        Name = "a",
                    }
                )
            )
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task A_default_is_set_changed_and_dropped()
    {
        var none = LoweredSchema.Of("module app; entity Item { id: Int @primary; a: String; }");

        var one = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; a: String @default(\"it's\"); }"
        );

        await using var database = await ChangedDatabase.CreateAsync(none);
        var table = none.Table("Item");

        await database.RunAsync(
            new ChangeColumnDefault(
                table,
                "a",
                null,
                ColumnLiteral.OrNone(one.Column("Item", "a").Default)
            )
        );

        await database.ShouldBeAsync(one);

        await database.RunAsync(
            new ChangeColumnDefault(
                table,
                "a",
                ColumnLiteral.OrNone(one.Column("Item", "a").Default),
                null
            )
        );

        await database.ShouldBeAsync(none);
    }

    [Test]
    public async Task Constraints_and_foreign_keys_are_added_renamed_and_removed()
    {
        const string Plain =
            "module app; entity Owner { id: Int @primary; } entity Item { id: Int @primary; a: Int; "
            + "owner_ref: Int? @column(\"owner_id\"); }";

        var plain = LoweredSchema.Of(Plain);
        var constrained = LoweredSchema.Of(Constrained("item_a_key", "cap", "item_owner_id_fkey"));
        var renamed = LoweredSchema.Of(Constrained("only_a", "ceiling", "item_owner_id_fkey"));
        await using var database = await ChangedDatabase.CreateAsync(plain);
        var table = plain.Table("Item");
        var key = constrained.ForeignKey("Item", "owner_id");

        await database.RunAsync(
            new AddConstraint(table, constrained.Constraint("Item", "item_a_key")),
            new AddConstraint(table, constrained.Constraint("Item", "cap")),
            new AddForeignKey(table, key)
        );

        await database.ShouldBeAsync(constrained);

        await database.RunAsync(
            new RenameConstraint(table, constrained.Constraint("Item", "item_a_key"), "only_a"),
            new RenameConstraint(table, constrained.Constraint("Item", "cap"), "ceiling")
        );

        await database.ShouldBeAsync(renamed);

        await database.RunAsync(
            new DropConstraint(table, renamed.Constraint("Item", "only_a")),
            new DropConstraint(table, renamed.Constraint("Item", "ceiling")),
            new DropForeignKey(table, key),
            new DropForeignKey(table, key),
            new DropConstraintByName(table, "never_there")
        );

        await database.ShouldBeAsync(plain);

        static string Constrained(string unique, string check, string foreignKey) =>
            $"module app; entity Owner {{ id: Int @primary; }} entity Item {{ id: Int @primary; "
            + $"a: Int @unique(name: \"{unique}\") @max(9, name: \"{check}\"); owner: Owner?; }}";
    }

    [Test]
    public async Task Rows_that_a_constraint_refuses_are_found_by_its_query()
    {
        var plain = LoweredSchema.Of(
            "module app; entity Owner { id: Int @primary; } "
                + "entity Item { id: Int @primary; a: Int?; b: String?; owner: Int?; o: Int? @column(\"owner_id\"); }"
        );

        var constrained = LoweredSchema.Of(
            "module app; entity Owner { id: Int @primary; } entity Item { id: Int @primary; "
                + "a: Int? @max(9); b: String? @regex(\"^x\"); owner: Int?; o: Owner? @column(\"owner_id\"); rules { unique(a, b); } }"
        );

        await using var database = await ChangedDatabase.CreateAsync(plain);

        await database.ExecuteAsync(
            "INSERT INTO app.item VALUES (1, 10, 'y', NULL, 5), (2, 1, 'x', NULL, NULL), "
                + "(3, 1, 'x', NULL, NULL), (4, NULL, NULL, NULL, NULL), (5, NULL, NULL, NULL, NULL)"
        );

        var table = plain.Table("Item");

        await ShouldFind(
            new AddConstraint(table, constrained.Constraint("Item", "item_a_b_key")),
            "1|x|2"
        );

        await ShouldFind(
            new AddConstraint(table, constrained.Constraint("Item", "item_a_max")),
            "1|10|y|~|5"
        );

        await ShouldFind(
            new AddConstraint(table, constrained.Constraint("Item", "item_b_regex")),
            "1|10|y|~|5"
        );

        await ShouldFind(
            new AddForeignKey(table, constrained.ForeignKey("Item", "owner_id")),
            "1|10|y|~|5"
        );

        async Task ShouldFind(DatabaseChange change, string row)
        {
            var (statement, failure) = await database.RefusedAsync(change);

            await Assert.That(failure.SqlState).IsEqualTo(statement.Refusal!.SqlState);

            await Assert
                .That(await database.RowsAsync(statement.Refusal.Query))
                .IsEquivalentTo([row]);
        }
    }

    [Test]
    public async Task What_an_older_version_named_is_found_by_what_it_is()
    {
        var before = LoweredSchema.Of(Schema("Customer"));
        var after = LoweredSchema.Of(Schema("Client"));
        await using var database = await ChangedDatabase.CreateAsync(before);

        // The names that an earlier version, or a person, gave.
        await database.ExecuteAsync(
            "ALTER TABLE app.customer RENAME CONSTRAINT customer_pkey TO old_key;"
                + "ALTER TABLE app.customer RENAME CONSTRAINT customer_mail_key TO old_unique;"
                + "ALTER TABLE app.customer RENAME CONSTRAINT customer_parent_id_fkey TO old_reference;"
        );

        await database.RunAsync([
            new RenameTable(before.Table("Customer"), "client"),
            .. DerivedNames.Between([
                new RenamedTable(
                    before.Entity("Customer"),
                    after.Entity("Client"),
                    new Dictionary<string, string>()
                ),
            ]),
        ]);

        await database.ShouldBeAsync(after);

        await database.ExecuteAsync(
            "ALTER TABLE app.client RENAME CONSTRAINT client_mail_key TO old_unique;"
                + "ALTER TABLE app.client ADD CONSTRAINT older_unique UNIQUE (mail);"
                + "ALTER TABLE app.client RENAME CONSTRAINT client_parent_id_fkey TO old_reference;"
        );

        await database.RunAsync(
            new DropConstraint(
                after.Table("Client"),
                after.Constraint("Client", "client_mail_key")
            ),
            new DropForeignKey(after.Table("Client"), after.ForeignKey("Client", "parent_id"))
        );

        await database.ShouldBeAsync(
            LoweredSchema.Of(
                "module app; entity Client { id: Int @primary; mail: String; "
                    + "parent: Int? @column(\"parent_id\"); }"
            )
        );

        static string Schema(string name) =>
            $"module app; entity {name} {{ id: Int @primary; mail: String @unique; parent: {name}?; }}";
    }

    [Test]
    public async Task A_foreign_key_made_by_hand_to_another_table_stays()
    {
        var schema = LoweredSchema.Of(
            "module app; entity Owner { id: Int @primary; } entity Other { id: Int @primary; } "
                + "entity Item { id: Int @primary; owner: Owner?; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(schema);

        await database.ExecuteAsync(
            "ALTER TABLE app.item ADD CONSTRAINT by_hand FOREIGN KEY (owner_id) REFERENCES app.other (id)"
        );

        await database.RunAsync(
            new DropForeignKey(schema.Table("Item"), schema.ForeignKey("Item", "owner_id"))
        );

        await Assert
            .That(
                await database.RowsAsync(
                    "SELECT conname FROM pg_constraint WHERE conrelid = 'app.item'::regclass AND contype = 'f'"
                )
            )
            .IsEquivalentTo(["by_hand"]);
    }

    [Test]
    public async Task Of_two_unique_over_one_column_the_one_with_a_dependent_stays()
    {
        var schema = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; a: Int @unique; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(schema);

        await database.ExecuteAsync(
            "ALTER TABLE app.item ADD CONSTRAINT older UNIQUE (a);"
                + "CREATE TABLE app.dependent (a integer REFERENCES app.item (a))"
        );

        var holder = (
            await database.RowsAsync(
                "SELECT i.relname FROM pg_constraint f JOIN pg_class i ON i.oid = f.conindid "
                    + "WHERE f.conrelid = 'app.dependent'::regclass"
            )
        )[0];

        var drop = new DropConstraint(
            schema.Table("Item"),
            schema.Constraint("Item", "item_a_key")
        );

        var left =
            "SELECT conname FROM pg_constraint WHERE conrelid = 'app.item'::regclass AND contype = 'u'";

        if (holder == "item_a_key")
        {
            var (_, failure) = await database.RefusedAsync(drop);

            await Assert.That(failure.SqlState).IsEqualTo("2BP01");
        }
        else
        {
            await database.RunAsync(drop);

            await Assert.That(await database.RowsAsync(left)).IsEquivalentTo([holder]);
        }
    }

    [Test]
    public async Task Of_two_unique_over_one_column_the_kept_one_is_renamed_only_to_a_name_that_is_free()
    {
        var first = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; a: Int @unique(name: \"first\"); }"
        );

        var second = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; a: Int @unique(name: \"second\"); }"
        );

        await using var database = await ChangedDatabase.CreateAsync(first);
        await database.ExecuteAsync("ALTER TABLE app.item ADD CONSTRAINT second UNIQUE (a)");

        await database.RunAsync(
            new RenameConstraint(first.Table("Item"), first.Constraint("Item", "first"), "second")
        );

        await database.ShouldBeAsync(second);
    }

    [Test]
    public async Task A_removal_while_another_unique_stays_takes_only_what_is_there()
    {
        var schema = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; a: Int @unique(name: \"first\"); }"
        );

        await using var database = await ChangedDatabase.CreateAsync(schema);
        var table = schema.Table("Item");
        var other = schema.Constraint("Item", "first") with { Name = "folded" };

        await database.RunAsync(new DropConstraint(table, other, othersRemain: true));

        await database.ShouldBeAsync(schema);
    }

    [Test]
    public async Task A_name_with_a_quote_is_only_a_name()
    {
        var schema = LoweredSchema.Of("module app; entity Item { id: Int @primary; a: Int; }");

        await using var database = await ChangedDatabase.CreateAsync(schema);

        await database.RunAsync(
            new DropConstraintByName(schema.Table("Item"), "x\", DROP COLUMN \"a")
        );

        await database.ShouldBeAsync(schema);
    }

    // Names of checks are of their table, so two of them that move between tables wait for nothing.
    [Test]
    public async Task Names_that_move_between_tables_are_given_in_one_pass()
    {
        static RenamedTable Table(string entity, string before, string after) =>
            new(
                LoweredSchema.Of(Checked(entity, before)).Entity(entity),
                LoweredSchema.Of(Checked(entity, after)).Entity(entity),
                new Dictionary<string, string>()
            );

        static string Checked(string entity, string name) =>
            $"module app; entity {entity} {{ id: Int @primary; a: Int @check(a > 0, name: \"{name}\"); }}";

        var renames = DerivedNames.Between([
            Table("First", "a", "b"),
            Table("Second", "b", "c"),
            Table("Third", "c", "b"),
        ]);

        await Assert.That(renames.Count).IsEqualTo(3);
    }

    // The check waits for a name of two keys that exchange theirs, and is not part of that exchange.
    [Test]
    public async Task A_name_that_waits_behind_an_exchange_is_given()
    {
        // The check is put first, so that its turn is looked for before that of the keys.
        static CreateTableStatement ChecksFirst(string module)
        {
            var table = LoweredSchema
                .Of(module)
                .Entity(module.Contains("First") ? "First" : "Second");

            return table with
            {
                TableConstraints =
                [
                    .. table.TableConstraints!.OrderBy(x => x.Kind != ConstraintIrKind.Check),
                ],
            };
        }

        static RenamedTable Table(string before, string after) =>
            new(ChecksFirst(before), ChecksFirst(after), new Dictionary<string, string>());

        static string First(string check, string unique) =>
            $"module app; entity First {{ id: Int @primary; a: Int @check(a > 0, name: \"{check}\"); "
            + $"b: Int @unique(name: \"{unique}\"); }}";

        static string Second(string unique) =>
            $"module app; entity Second {{ id: Int @primary; b: Int @unique(name: \"{unique}\"); }}";

        var renames = DerivedNames.Between([
            Table(First("x", "n"), First("n", "m")),
            Table(Second("m"), Second("n")),
        ]);

        await Assert.That(renames.Count).IsEqualTo(4);
    }

    [Test]
    public async Task A_sql_block_that_ends_in_a_comment_is_one_statement()
    {
        var block = new RunSql(SqlDialects.PostgreSql, "SELECT 1 -- the end");

        await Assert
            .That(block.StatementsFor(SqlDialects.PostgreSql))
            .IsEquivalentTo(["SELECT 1 -- the end"]);
    }

    [Test]
    public async Task A_sql_block_reaches_the_server_as_it_is_written()
    {
        var schema = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; tags: String?; }"
        );

        await using var database = await ChangedDatabase.CreateAsync(schema);

        var body = """

            -- a comment; with a semicolon
            CREATE FUNCTION app.sign_of(n int) RETURNS int LANGUAGE sql
            BEGIN ATOMIC
              SELECT CASE WHEN n > 0 THEN 1 ELSE 0 END;
              SELECT CASE WHEN n > 0 THEN 1 ELSE -1 END;
            END;
            INSERT INTO app.item VALUES (app.sign_of(-5), ':x @y $1 {0} ; \ '), (app.sign_of(5), E'a\';b');
            UPDATE app.item SET tags = tags || array_to_string((ARRAY['p', 'q'])[n:n], '') FROM (SELECT 1 AS n) s WHERE item.id = s.n;
            DO $$ BEGIN PERFORM 1; END $$  -- the last one has no semicolon

            """;

        await database.RunAsync(
            new RunSql(SqlDialects.PostgreSql, body),
            new RunSql(SqlDialects.Sqlite, "THIS IS NOT SQL;")
        );

        await Assert
            .That(await database.RowsAsync("SELECT * FROM app.item ORDER BY id"))
            .IsEquivalentTo(["-1|:x @y $1 {0} ; \\ ", "1|a';bp"]);
    }

    [Test]
    public async Task A_change_that_cannot_stand_is_not_constructed()
    {
        var schema = LoweredSchema.Of(
            "module app; entity Item { id: Int @primary; a: Int @unique; }",
            "module team; entity Member { id: Int @primary @generated; other: Member?; }"
        );

        var table = schema.Table("Item");
        var key = new ConstraintDef(ConstraintIrKind.PrimaryKey, ["id"], null, "item_pkey");

        Action[] refused =
        [
            () => _ = new AddColumn(table, schema.Column("Item", "id")),
            () => _ = new AddColumn(table, schema.Column("Member", "id")),
            () => _ = new AddConstraint(table, key),
            () => _ = new DropConstraint(table, key),
            () => _ = new RenameColumn(table, "a", "a"),
            () => _ = new RenameTable(table, "item"),
            () => _ = new MoveTable(table, "app"),
            () =>
                _ = new ChangeColumnDefault(
                    table,
                    "a",
                    ColumnLiteral.From("1"),
                    ColumnLiteral.From("1")
                ),
            () => _ = new RenameConstraint(table, key, "item_pkey"),
            () => _ = new DropSchema("public"),
            () => _ = new RenameSchema("app", "app"),
            () => _ = new RunSql(SqlDialects.PostgreSql, "SELECT 1; COMMIT;"),
            () => _ = new RunSql(SqlDialects.PostgreSql, "SELECT 1 } "),
            () => _ = new RunSql(default, "SELECT 1"),
            () => _ = new RunSql(SqlDialects.Sqlite, "SELECT 1; } COMMIT"),
            () => _ = new DropConstraint(table, CheckOf("a"), othersRemain: true),
            () =>
                _ = new ChangeColumnDefault(
                    table,
                    "a",
                    ColumnLiteral.From("1"),
                    ColumnLiteral.From("")
                ),
            () => _ = new AddConstraint(table, CheckOf("a") with { Condition = null }),
            () =>
                _ = new AddConstraint(
                    table,
                    CheckOf("a") with
                    {
                        Kind = ConstraintIrKind.Regex,
                        Columns = ["a"],
                        Condition = null,
                    }
                ),
            () =>
                _ = new AddConstraint(
                    table,
                    schema.Constraint("Item", "item_a_key") with
                    {
                        Columns = [],
                    }
                ),
        ];

        foreach (var construction in refused)
        {
            await Assert.That(construction).Throws<ArgumentException>();
        }
    }

    private static ConstraintDef CheckOf(string column) =>
        LoweredSchema
            .Of(
                $"module app; entity Item {{ id: Int @primary; a: Int; rules {{ check({column} > 0, name: \"c\"); }} }}"
            )
            .Constraint("Item", "c");

    private static CreateTable Created(LoweredSchema schema, string entity) =>
        new(schema.Entity(entity) with { ForeignKeys = null });
}
