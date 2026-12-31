using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Emit;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// One test per row of "What `create` writes" (specs/031), named after it.
public class CreateTests
{
    private const string Head = "module m; entity Item { id: Int @primary; ";

    private const string Created1 = "create module m; create entity Item { id: Int @primary; ";

    private const string PassOfSeat = "entity Pass { id: Int @primary; seat: Seat? }";

    private static string[] From(string members) => [Created1 + members + " }"];

    [Test]
    public async Task New_module_entity_optional_member_or_reference_is_written_as_it_is()
    {
        await Assert
            .That(
                Created(
                    [],
                    Head + "owner: Person?; note: String?; } entity Person { id: Int @primary; }"
                )
            )
            .IsEqualTo(
                """
                create module m

                create entity Item {
                  id: Int @primary
                  note: String?
                  owner: Person?
                }

                create entity Person {
                  id: Int @primary
                }

                """
            );

        await Assert
            .That(
                Created(
                    From(""),
                    Head + "owner: Person?; note: String?; } entity Person { id: Int @primary; }"
                )
            )
            .IsEqualTo(
                """
                module m

                create entity Person {
                  id: Int @primary
                }

                alter entity Item {
                  add note: String?
                  add owner: Person?
                }

                """
            );
    }

    [Test]
    public async Task Required_to_optional_wider_type_or_looser_constraint_is_written_as_it_is()
    {
        await Assert
            .That(
                Created(
                    From("a: String; b: Int; c: String @max_length(10); d: Int @min(5);"),
                    Head + "a: String?; b: Long; c: String @max_length(20); d: Int @min(1); }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  alter a: String?
                  alter b: Long
                  alter c: String @max_length(20)
                  alter d: Int @min(1)
                }

                """
            );
    }

    [Test]
    public async Task Constraint_removed_is_written_as_it_is()
    {
        await Assert
            .That(
                Created(
                    [
                        "create module m; create entity Item { id: Int @primary; a: Int; b: Int; c: Int @unique; rules { unique(a, b); check(a != b, name: \"apart\") } }",
                    ],
                    Head + "a: Int; b: Int; c: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  remove unique(a, b)
                  remove check(name: "apart")
                  alter c: Int
                }

                """
            );
    }

    [Test]
    public async Task Member_entity_or_module_gone_is_written_as_keep()
    {
        await Assert
            .That(
                Created(
                    [
                        "create module m; create entity Item { id: Int @primary; note: String; owner: Person }; create entity Person { id: Int @primary }; create entity Line { id: Int @primary; tag: Tag }; create entity Tag { id: Int @primary }; create module other; create entity Gone { id: Int @primary }",
                    ],
                    Head + "} entity Unrelated { id: Int @primary; }"
                )
            )
            .IsEqualTo(
                """
                module m

                create entity Unrelated {
                  id: Int @primary
                }

                alter entity Item {
                  keep note            // drop note
                  // The foreign key of "owner_id" goes; the column and its data stay.
                  keep owner           // drop owner
                }

                keep entity Person   // drop entity Person

                // Its foreign keys go; the table and its data stay.
                keep entity Line     // drop entity Line

                keep entity Tag      // drop entity Tag

                module other

                keep entity Gone     // drop entity Gone

                keep module other    // drop module other

                """
            );
    }

    [Test]
    public async Task Kept_member_back_optional_of_the_same_type_is_restored_with_a_warning()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String?;"), "module m; alter entity Item { keep note }"],
                    Head + "note: String?; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  // The column comes back with the data it was kept with, which may be out of date.
                  restore note: String?
                }

                """
            );
    }

    [Test]
    public async Task Kept_member_back_required_is_restored_with_todo()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String @unique;"), "module m; alter entity Item { keep note }"],
                    Head + "note: String; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  remove constraint "item_note_key"
                  // The column comes back with its data; rows written meanwhile hold no value.
                  restore note: String = todo
                }

                """
            );
    }

    [Test]
    public async Task Kept_entity_or_module_back_is_restored_then_altered()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String?;"), "module m; keep entity Item; keep module m"],
                    Head + "other: Int?; }"
                )
            )
            .IsEqualTo(
                """
                // The database schema that was kept comes back.
                restore module m

                module m

                // The entity comes back with its rows, which may be out of date.
                restore entity Item

                alter entity Item {
                  add other: Int?
                  keep note            // drop note
                }

                """
            );
    }

    [Test]
    public async Task Kept_reference_back_has_the_warning_and_the_query()
    {
        await Assert
            .That(
                Created(
                    [
                        "create module app; create entity Order { id: Int @primary; coupon: Coupon? }; create entity Coupon { id: Int @primary }",
                        "module app; alter entity Order { keep coupon }",
                    ],
                    "module app; entity Order { id: Int @primary; coupon: Coupon? } entity Coupon { id: Int @primary }"
                )
            )
            .IsEqualTo(
                """
                module app

                alter entity Order {
                  // The foreign key of "coupon_id" comes back: rows may refer to a Coupon that is gone. Find them with
                  // PostgreSQL: SELECT child.* FROM "app"."order" AS child LEFT JOIN "app"."coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
                  // SQLite:     SELECT child.* FROM "app.order" AS child LEFT JOIN "app.coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
                  restore coupon: Coupon?
                }

                """
            );
    }

    // 095: a project of one database is given the query of that database alone.
    [Test]
    [Arguments("Sqlite", "// SQLite: ", "// PostgreSQL: ")]
    [Arguments("PostgreSql", "// PostgreSQL: ", "// SQLite: ")]
    public async Task Kept_reference_back_has_the_query_of_the_one_database(
        string database,
        string given,
        string other
    )
    {
        var text = CreatedFor(
            Enum.Parse<TargetDatabase>(database),
            [
                "create module app; create entity Order { id: Int @primary; coupon: Coupon? }; create entity Coupon { id: Int @primary }",
                "module app; alter entity Order { keep coupon }",
            ],
            "module app; entity Order { id: Int @primary; coupon: Coupon? } entity Coupon { id: Int @primary }"
        );

        await Assert.That(text).Contains(given);
        await Assert.That(text).DoesNotContain(other);
    }

    // 095: what 'A' keeps holds no name of 'B' where only its own table counts.
    [Test]
    [Arguments("module m; entity B { id: Int @primary; code: String @unique(name: \"uq\") }")]
    [Arguments(
        "module m; entity A { id: Int @primary } entity B { id: Int @primary; code: String @unique(name: \"uq\") }"
    )]
    public async Task A_project_of_SQLite_alone_is_not_blocked_by_a_name_of_another_table(
        string project
    )
    {
        var text = CreatedFor(
            TargetDatabase.Sqlite,
            [
                "create module m; "
                    + "create entity A { id: Int @primary; code: String @unique(name: \"uq\") }; "
                    + "create entity B { id: Int @primary; code: String @unique(name: \"uq\") }",
            ],
            project
        );

        await Assert.That(text).DoesNotContain("todo");
    }

    // The column that 'A' keeps still has its 'unique', in the table where another one asks for the name.
    [Test]
    public async Task A_project_of_SQLite_alone_is_blocked_by_a_name_that_its_table_keeps()
    {
        var text = CreatedFor(
            TargetDatabase.Sqlite,
            [
                "create module m; create entity A { id: Int @primary; code: String @unique(name: \"uq\") }",
            ],
            "module m; entity A { id: Int @primary; other: String? @unique(name: \"uq\") }"
        );

        await Assert.That(text).Contains("todo");
    }

    // 095: the 63 bytes that PostgreSQL keeps of a column are none of SQLite.
    [Test]
    public async Task A_project_of_SQLite_alone_adds_a_column_that_differs_past_63_bytes()
    {
        const string start = "n23456789012345678901234567890123456789012345678901234567890123";

        var text = CreatedFor(
            TargetDatabase.Sqlite,
            [
                $"create module m; create entity A {{ id: Int @primary; one: Int? @column(\"{start}a\") }}",
            ],
            $"module m; entity A {{ id: Int @primary; two: Int? @column(\"{start}b\") }}"
        );

        await Assert.That(text).DoesNotContain("takes the column");
        await Assert.That(text).DoesNotContain("todo");
    }

    // 095: a project of one database writes 'sql' alone.
    [Test]
    [Arguments("Every", "Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks,")]
    [Arguments("PostgreSql", "Replace `todo` by `sql` blocks,")]
    [Arguments("Sqlite", "Replace `todo` by `sql` blocks,")]
    public async Task A_declare_names_the_blocks_that_the_project_can_write(
        string database,
        string said
    )
    {
        var text = CreatedFor(
            Enum.Parse<TargetDatabase>(database),
            [.. From("note: String?;"), "module m; alter entity Item { keep note }"],
            Head + "note: Int?; }"
        );

        await Assert.That(text).Contains(said);
    }

    [Test]
    public async Task Kept_member_back_with_a_type_that_does_not_widen_is_declared()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String?;"), "module m; alter entity Item { keep note }"],
                    Head + "note: Int?; }"
                )
            )
            .IsEqualTo(
                """
                module m

                # create cannot write this change. Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks, or leave `run {}`
                # if every database already has it (see `migration mark`).
                # The SQL gives each of these columns its new type, the copies of a changed one among them:
                #   postgres: "m"."item"."note" integer
                #   sqlite: "m.item"."note" INTEGER, with no CHECK of a size
                declare {
                  alter entity Item {
                    // The column comes back with the data it was kept with, which may be out of date.
                    restore note: Int?
                  }
                } run {
                  todo
                }

                """
            );
    }

    [Test]
    [Arguments("", "add data: Bytes?")]
    [Arguments("data: Bytes?;", null)]
    public async Task Bytes_that_become_required_are_filled_between_two_changes(
        string before,
        string? optional
    )
    {
        var written = Created([.. From(before)], Head + "data: Bytes; }");

        // Bytes have no literal, so no 'todo' of a value could be replaced.
        await Assert.That(written).DoesNotContain("= todo");
        await Assert.That(written).Contains("\ntodo\n");
        await Assert.That(written).Contains("alter data: Bytes");

        if (optional is not null)
        {
            await Assert.That(written).Contains(optional);
        }
    }

    [Test]
    public async Task Changed_column_table_or_schema_is_altered()
    {
        await Assert
            .That(
                Created(
                    From("note: String?;"),
                    "module m @schema(\"s\"); @table(\"things\") entity Item { id: Int @primary; note: String? @column(\"text\") }"
                )
            )
            .IsEqualTo(
                """
                alter module m @schema("s")

                module m

                alter @table("things") entity Item

                alter entity Item {
                  alter note: String? @column("text")
                }

                """
            );
    }

    [Test]
    public async Task Unique_check_or_narrower_bound_has_a_warning()
    {
        await Assert
            .That(
                Created(
                    From("a: Int; b: Int; c: String @max_length(20); d: Int;"),
                    "module m; entity Item { id: Int @primary; a: Int; b: Int; c: String @max_length(10); d: Int @unique; rules { unique(a, b); check(a < b) } }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  alter c: String @max_length(10)
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  alter d: Int @unique
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add unique(a, b)
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add check(a < b)
                }

                """
            );
    }

    [Test]
    public async Task One_name_gone_and_one_added_of_the_same_type_suggests_a_rename()
    {
        await Assert
            .That(Created(From("mail: String?;"), Head + "email: String?; }"))
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  // Is `email` the old `mail`? Then write this instead of the `add` and the `keep`:
                  // rename mail to email
                  add email: String?
                  keep mail            // drop mail
                }

                """
            );
    }

    [Test]
    public async Task The_same_over_one_column_is_todo()
    {
        await Assert
            .That(Created(From("mail: String?;"), Head + "email: String? @column(\"mail\"); }"))
            .IsEqualTo(
                """
                module m

                // `Item.email` takes the column "mail" of `mail`: decide between a rename and another column.
                // alter entity Item { rename mail to email }
                todo

                """
            );
    }

    [Test]
    public async Task Required_member_added_or_made_required_takes_todo()
    {
        await Assert
            .That(Created(From("a: String?;"), Head + "a: String; b: Int; }"))
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  // Rows that exist may hold no value; give them one.
                  alter a: String = todo
                  // Existing rows need a value, or make it optional: `b: Int?`.
                  add b: Int = todo
                }

                """
            );
    }

    [Test]
    public async Task Required_member_with_default_or_concurrency_is_added_as_it_is()
    {
        await Assert
            .That(
                Created(
                    From(""),
                    Head + "a: String @default(\"open\"); version: Int @concurrency; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  add a: String @default("open")
                  add version: Int @concurrency
                }

                """
            );
    }

    [Test]
    public async Task Default_or_concurrency_changed_is_altered()
    {
        await Assert
            .That(
                Created(
                    From("a: Int @default(1); b: Int @default(2); c: Int; d: Int @concurrency;"),
                    Head + "a: Int @default(3); b: Int; c: Int @default(4); d: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  alter a: Int @default(3)
                  alter b: Int
                  alter c: Int @default(4)
                  alter d: Int
                }

                """
            );
    }

    [Test]
    public async Task Generated_added_or_removed_is_declared()
    {
        await Assert
            .That(Created(From(""), "module m; entity Item { id: Int @primary @generated }"))
            .IsEqualTo(
                """
                module m

                # create cannot write this change. Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks, or leave `run {}`
                # if every database already has it (see `migration mark`).
                declare {
                  alter entity Item {
                    alter id: Int @primary @generated
                  }
                } run {
                  todo
                }

                """
            );
    }

    [Test]
    public async Task Changed_name_of_a_constraint_is_written_as_it_is()
    {
        await Assert
            .That(
                Created(
                    [
                        "create module m; create entity Item { id: Int @primary; a: Int; b: Int; c: Int @unique; rules { unique(a, b) } }",
                    ],
                    "module m; entity Item { id: Int @primary; a: Int; b: Int; c: Int @unique(name: \"one\"); rules { unique(a, b, name: \"pair\") } }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  remove unique(a, b)
                  alter c: Int @unique(name: "one")
                  add unique(a, b, name: "pair")
                }

                """
            );
    }

    [Test]
    public async Task One_entity_gone_and_one_added_over_the_same_table_is_todo()
    {
        await Assert
            .That(
                Created(
                    From(""),
                    "module m; @table(\"item\") entity Thing { id: Int @primary } entity Line { id: Int @primary; thing: Thing }"
                )
            )
            .IsEqualTo(
                """
                module m

                // `Thing` has the table of `Item`: if it is the same entity, write this instead.
                // rename entity Item to Thing
                // alter @table("item") entity Thing
                todo

                // `Line` waits for `Thing`, which is not written yet.
                todo

                """
            );
    }

    // A blocked entity keeps its table where it is, and so the names of its kept columns there.
    [Test]
    public async Task A_name_that_a_column_of_a_blocked_entity_keeps_is_taken_in_the_schema_it_is_in()
    {
        var text = Created(
            [
                "create module m; create entity Item { id: Int @primary; code: Int? @unique(name: \"held\"); a: Int? }",
                "module m; alter entity Item { keep code }",
            ],
            "module m; @table(schema: \"other\") entity Item { id: Int @primary; b: Int? @column(\"a\") }"
                + " entity Note { id: Int @primary; text: Int? @unique(name: \"held\") }"
        );

        await Assert.That(text).DoesNotContain("create entity Note");
        await Assert
            .That(text)
            .Contains("\"held\" is the name of a constraint that `m.Item` keeps");
    }

    // What leaves a blocked entity has not left yet, so it holds nothing where the entity would go.
    [Test]
    public async Task A_name_of_a_blocked_entity_is_free_in_the_schema_it_does_not_move_to()
    {
        var text = Created(
            [
                "create module m; create entity Item { id: Int @primary; code: Int? @unique(name: \"held\"); a: Int? }",
            ],
            "module m; @table(schema: \"other\") entity Item { id: Int @primary; b: Int? @column(\"a\") }"
                + " @table(schema: \"other\") entity Note { id: Int @primary; text: Int? @unique(name: \"held\") }"
        );

        await Assert.That(text).Contains("entity Note {");
    }

    [Test]
    public async Task A_member_over_the_column_of_another_that_left_is_todo()
    {
        await Assert
            .That(Created(From("a: String?; b: Int?;"), Head + "b: Int? @column(\"a\"); }"))
            .IsEqualTo(
                """
                module m

                // `Item.b` takes the column "a" of `a`: decide between a rename and another column.
                // alter entity Item { rename a to b }
                todo

                """
            );
    }

    [Test]
    public async Task New_unique_required_member_is_added_optional_filled_then_required()
    {
        await Assert
            .That(
                Created(
                    [
                        "create module m; create entity Item { id: Int @primary }; create entity Person { id: Int @primary }",
                    ],
                    "module m; entity Item { id: Int @primary; code: String @unique; owner: Person @unique } entity Person { id: Int @primary }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  add code: String? @unique
                  add owner: Person? @unique
                }

                // Give each row that exists its own value before the members below are required.
                todo

                alter entity Item {
                  alter code: String @unique
                  alter owner: Person @unique
                }

                """
            );
    }

    // The default is one value, which cannot fill two rows, and neither can the 0 of a version.
    [Test]
    public async Task New_unique_required_member_with_a_default_or_concurrency_is_filled_too()
    {
        await Assert
            .That(
                Created(
                    From(""),
                    Head
                        + "a: String @unique @default(\"open\"); version: Int @unique @concurrency; "
                        + "note: String? @unique @default(\"open\"); }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  add a: String? @unique
                  add version: Int? @unique
                  add note: String? @unique
                }

                // Give each row that exists its own value before the members below are required.
                todo

                alter entity Item {
                  alter a: String @default("open") @unique
                  alter version: Int @concurrency @unique
                  alter note: String? @default("open") @unique
                }

                """
            );
    }

    // The foreign keys that wait are created before the 'run' of the declare, when every table has to be there.
    [Test]
    public async Task A_new_entity_that_reaches_a_changed_key_through_another_new_one_waits_with_it()
    {
        await Assert
            .That(
                Created(
                    ["create module m; create entity K { id: Int @primary }"],
                    "module m; entity A { id: Int @primary } entity C { id: Int @primary; b: B } "
                        + "entity B { id: Int @primary; k: K; c: C? } entity K { id: String @primary }"
                )
            )
            .IsEqualTo(
                """
                module m

                create entity A {
                  id: Int @primary
                }

                # create cannot write this change. Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks, or leave `run {}`
                # if every database already has it (see `migration mark`).
                # The SQL gives each of these columns its new type, the copies of a changed one among them:
                #   postgres: "m"."k"."id" text
                #   sqlite: "m.k"."id" TEXT, with no CHECK of a size
                declare {
                  alter entity K {
                    alter id: String @primary
                  }
                } run {
                  todo
                }

                create entity C {
                  id: Int @primary
                  b: B
                }

                create entity B {
                  id: Int @primary
                  k: K
                  c: C?
                }

                """
            );
    }

    [Test]
    public async Task Type_that_does_not_widen_or_a_changed_key_is_declared()
    {
        await Assert
            .That(
                Created(
                    [
                        "create module m; create entity Customer { id: Int @primary; a: String? }; create entity Order { id: Int @primary; customer: Customer }",
                    ],
                    "module m; entity Customer { id: Uuid @primary; a: Int? } entity Order { id: Int @primary; customer: Customer }"
                )
            )
            .IsEqualTo(
                """
                module m

                # create cannot write this change. Replace `todo` by `sql`, `postgres::sql` or `sqlite::sql` blocks, or leave `run {}`
                # if every database already has it (see `migration mark`).
                # The SQL gives each of these columns its new type, the copies of a changed one among them:
                #   postgres: "m"."customer"."id" uuid
                #   postgres: "m"."customer"."a" integer
                #   postgres: "m"."order"."customer_id" uuid
                #   sqlite: "m.customer"."id" TEXT, with no CHECK of a size
                #   sqlite: "m.customer"."a" INTEGER, with no CHECK of a size
                #   sqlite: "m.order"."customer_id" TEXT, with no CHECK of a size
                declare {
                  alter entity Customer {
                    alter id: Uuid @primary
                    alter a: Int?
                  }
                  alter entity Order {
                    alter customer: Customer
                  }
                } run {
                  todo
                }

                """
            );
    }

    [Test]
    public async Task Indexes_sql_and_data_statements_are_never_written()
    {
        await Assert
            .That(
                Created(
                    [.. From(""), "module m; sql { CREATE INDEX i ON m.item (id); }"],
                    Head + "}"
                )
            )
            .IsEqualTo("");
    }

    [Test]
    public async Task The_second_migration_of_the_first_story_is_the_one_of_the_specification()
    {
        const string First =
            "create module shop; create entity Customer { id: Int @primary; mail: String @unique; notes: String?; fax: String? }";

        await Assert
            .That(
                Created(
                    [First],
                    "module shop; entity Customer { id: Int @primary; mail: String @unique; phone: String } entity Order { id: Int @primary; customer: Customer }"
                )
            )
            .IsEqualTo(
                """
                module shop

                create entity Order {
                  id: Int @primary
                  customer: Customer
                }

                alter entity Customer {
                  // Existing rows need a value, or make it optional: `phone: String?`.
                  add phone: String = todo
                  keep notes           // drop notes
                  keep fax             // drop fax
                }

                """
            );
    }

    [Test]
    public async Task Two_new_entities_that_refer_to_each_other_are_created()
    {
        await Assert
            .That(
                Created(
                    [],
                    "module m; entity Team { id: Int @primary; lead: User? } entity User { id: Int @primary; team: Team }"
                )
            )
            .Contains("lead: User?");
    }

    [Test]
    public async Task A_kept_entity_that_comes_back_has_the_query_of_each_of_its_references()
    {
        var text = Created(
            [
                "create module m; create entity Item { id: Int @primary; owner: Person? }; create entity Person { id: Int @primary }",
                "module m; keep entity Item",
            ],
            "module m; entity Item { id: Int @primary; owner: Person? } entity Person { id: Int @primary }"
        );

        await Assert.That(text).Contains("// PostgreSQL: SELECT child.* FROM \"m\".\"item\"");
        await Assert.That(text).Contains("// SQLite:     SELECT child.* FROM \"m.item\"");
        await Assert.That(text).Contains("restore entity Item");
    }

    // SQLite has no case in the names of tables, so the two are one table there.
    [Test]
    public async Task A_new_table_that_differs_in_case_alone_from_a_gone_one_is_todo()
    {
        await Assert
            .That(
                Created(
                    ["create module m; create @table(\"things\") entity Old { id: Int @primary }"],
                    "module m; @table(\"Things\") entity New { id: Int @primary }"
                )
            )
            .Contains("// rename entity Old to New");
    }

    [Test]
    public async Task The_tables_of_a_module_that_cannot_move_stay_taken()
    {
        var text = Created(
            [
                "create module a; create entity X { id: Int @primary }; create module b @schema(\"s\"); create entity X { id: Int @primary }",
                "module b; keep entity X",
            ],
            "module a @schema(\"s\"); entity X { id: Int @primary }",
            "module c @schema(\"a\"); entity X { id: Int @primary }"
        );

        await Assert.That(text).Contains("// `X` has the table of `a.X`");
        await Assert.That(text).DoesNotContain("create entity X");
    }

    [Test]
    public async Task A_module_that_takes_the_schema_of_one_that_leaves_it_is_written_after_it()
    {
        string[] migrations =
        [
            "create module a; create entity X { id: Int @primary }; create module b @schema(\"s\"); create entity X { id: Int @primary }",
        ];

        var text = Created(
            migrations,
            "module a @schema(\"s\"); entity X { id: Int @primary }",
            "module b @schema(\"t\"); entity X { id: Int @primary }"
        );

        var leaving = text.IndexOf("alter module b @schema(\"t\")", StringComparison.Ordinal);
        var taking = text.IndexOf("alter module a @schema(\"s\")", StringComparison.Ordinal);

        await Assert.That(leaving).IsGreaterThanOrEqualTo(0);
        await Assert.That(taking).IsGreaterThan(leaving);
    }

    [Test]
    public async Task A_table_is_taken_after_the_one_that_has_it_leaves()
    {
        var text = Created(
            [
                "create module m; create @table(\"a\") entity A { id: Int @primary }; create @table(\"b\") entity B { id: Int @primary }",
            ],
            "module m; @table(\"b\") entity A { id: Int @primary } @table(\"c\") entity B { id: Int @primary }"
        );

        var leaving = text.IndexOf("alter @table(\"c\") entity B", StringComparison.Ordinal);
        var taking = text.IndexOf("alter @table(\"b\") entity A", StringComparison.Ordinal);

        await Assert.That(leaving).IsGreaterThanOrEqualTo(0);
        await Assert.That(taking).IsGreaterThan(leaving);
    }

    [Test]
    public async Task An_entity_is_kept_before_the_one_it_refers_to()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary }; create entity Item { id: Int @primary; owner: Person }",
            ],
            "module m"
        );

        var referrer = text.IndexOf("keep entity Item", StringComparison.Ordinal);
        var referred = text.IndexOf("keep entity Person", StringComparison.Ordinal);

        await Assert.That(referrer).IsGreaterThanOrEqualTo(0);
        await Assert.That(referred).IsGreaterThan(referrer);
    }

    [Test]
    public async Task A_kept_reference_to_a_dropped_entity_is_todo()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary }; create entity Item { id: Int @primary; owner: Person? }",
                "module m; keep entity Item; drop entity Person",
            ],
            "module m; entity Item { id: Int @primary }"
        );

        await Assert.That(text).Contains("referred to a Person that was dropped");
        await Assert.That(text).DoesNotContain("restore entity Item");
    }

    [Test]
    public async Task A_kept_reference_to_an_entity_that_loses_its_key_is_todo()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary }; create entity Item { id: Int @primary; owner: Person? }",
                "module m; keep entity Item",
            ],
            "module m; entity Person { id: Int } entity Item { id: Int @primary }"
        );

        await Assert.That(text).Contains("which has no key that it could hold: its column");
        await Assert.That(text).DoesNotContain("restore entity Item");
    }

    // The key of Spot goes through Seat: without it, nothing says the key that Pass holds but the columns it left.
    [Test]
    [Arguments("drop entity Seat", "")]
    [Arguments(
        "drop entity Seat; create entity Seat { id: Uuid @primary }",
        "entity Seat { id: Uuid @primary }"
    )]
    [Arguments(
        "declare { alter entity Seat { remove primary(row, column) } } run { }",
        "entity Seat { row: Int; column: Int }"
    )]
    public async Task A_kept_reference_to_a_key_that_reaches_no_other_is_todo(
        string change,
        string left
    )
    {
        string[] migrations =
        [
            "create module m; create entity Seat { row: Int; column: Int; rules { primary(row, column) } }; "
                + "create entity Spot { seat: Seat; day: Int; rules { primary(seat, day) } }; "
                + "create entity Pass { id: Int @primary; spot: Spot? }",
            $"module m; keep entity Pass; keep entity Spot; {change}",
        ];

        var restored = Created(migrations, $"module m; {left} entity Pass {{ id: Int @primary; }}");

        await Assert
            .That(restored)
            .Contains(
                "`Pass.spot` refers to Spot, which has no key that it could hold: its columns have to go first"
            );

        await Assert.That(restored).DoesNotContain("restore entity Pass");

        // What has nothing to do with them is written as ever.
        await Assert
            .That(Created(migrations, $"module m; {left} entity Other {{ id: Int @primary; }}"))
            .IsEqualTo("module m\n\ncreate entity Other {\n  id: Int @primary\n}\n");

        await Assert
            .That(
                Created(
                    [.. migrations, "module m; alter entity Pass { drop spot }"],
                    $"module m; {left} entity Pass {{ id: Int @primary; }}"
                )
            )
            .Contains("restore entity Pass");
    }

    // The project exchanges the columns of the parts in the change that keeps the reference, or brings it back.
    [Test]
    [Arguments("", "", "", false)]
    [Arguments("beside: Seat?;", "alter entity Seat { keep beside }", "", true)]
    [Arguments("", "alter entity Seat { drop beside }; keep entity Pass", PassOfSeat, true)]
    [Arguments(
        "",
        "alter entity Seat { drop beside }; alter entity Pass { keep seat }",
        PassOfSeat,
        true
    )]
    public async Task A_reference_is_kept_and_restored_beside_an_exchange_of_columns(
        string beside,
        string change,
        string pass,
        bool isDeclared
    )
    {
        var text = Created(
            [
                "create module m; create entity Seat { row: Int; column: Int; beside: Seat?; rules { primary(row, column) } }; "
                    + $"create {PassOfSeat}",
                $"module m; {change}",
            ],
            "module m; entity Seat { row: Int @column(\"column\"); column: Int @column(\"row\"); "
                + $"{beside} rules {{ primary(row, column) }} }} {pass}"
        );

        await Assert.That(text.Contains("declare {")).IsEqualTo(isDeclared);
    }

    // The columns of the key stay, and what they are called in the reference is exchanged.
    [Test]
    [Arguments("alter entity Pass { keep seat }", "restore seat: Seat?")]
    [Arguments("keep entity Pass", "restore entity Pass")]
    public async Task A_kept_reference_whose_parts_exchanged_their_names_comes_back_in_a_declare(
        string keep,
        string restore
    )
    {
        const string First =
            "create module m; "
            + "create entity Seat { row: Int @column(\"r\"); column: Int @column(\"c\"); rules { primary(row, column) } }; "
            + "create entity Pass { id: Int @primary; seat: Seat? }";

        const string Exchange =
            "alter entity Seat { rename row to aside; rename column to row; rename aside to column }";

        const string Project =
            "module m; entity Seat { column: Int @column(\"r\"); row: Int @column(\"c\"); rules { primary(column, row) } } "
            + "entity Pass { id: Int @primary; seat: Seat? }";

        var crossed = Created([First, $"module m; {keep}; {Exchange}"], Project);

        await Assert.That(crossed).Contains("declare {");
        await Assert.That(crossed).Contains(restore);
        await Assert
            .That(crossed)
            .Contains("\"seat_row\" holds the part that is called column now.");

        var kept = Created(
            [First, $"module m; {keep}; {Exchange}; {Exchange}"],
            Project
                .Replace("primary(column, row)", "primary(row, column)")
                .Replace(
                    "column: Int @column(\"r\"); row: Int",
                    "row: Int @column(\"r\"); column: Int"
                )
        );

        await Assert.That(kept).DoesNotContain("declare {");
        await Assert.That(kept).DoesNotContain("holds the part");
        await Assert.That(kept).Contains(restore);
    }

    // The key has other parts, more of them or one alone, when what was kept of it comes back.
    [Test]
    [Arguments(
        "alter entity Pass { keep seat }",
        "seat: Seat? by (hall shared, row shared, column)",
        "drop column; rename id to column;",
        "primary(hall, row, column)",
        "hall: Int; row: Int; column: Int; rules { primary(hall, row, column); }"
    )]
    [Arguments(
        "keep entity Pass",
        "seat: Seat? by (hall shared, row shared, column)",
        "drop column; rename id to column;",
        "primary(hall, row, column)",
        "hall: Int; row: Int; column: Int; rules { primary(hall, row, column); }"
    )]
    [Arguments(
        "alter entity Pass { keep seat }",
        "seat: Seat?",
        "",
        "primary(id)",
        "hall: Int; row: Int; column: Int; id: Int @primary;"
    )]
    [Arguments(
        "keep entity Pass",
        "seat: Seat?",
        "",
        "primary(id)",
        "hall: Int; row: Int; column: Int; id: Int @primary;"
    )]
    public async Task A_kept_reference_comes_back_in_a_declare_to_a_key_of_other_parts(
        string keep,
        string seat,
        string changes,
        string key,
        string members
    )
    {
        var text = Created(
            [
                "create module m; create entity Seat { hall: Int; row: Int; column: Int; "
                    + "id: Int; rules { primary(hall, row, column) } }; create entity Pass { id: Int @primary; hall: Int; row: Int; "
                    + "seat: Seat? by (hall shared, row shared, column) }",
                $"module m; {keep}",
                "module m; declare { alter entity Seat { remove primary(hall, row, column); "
                    + $"{changes} add {key} }} }} run {{ sql {{ SELECT 1 }} }}",
            ],
            $"module m; entity Seat {{ {members} }} "
                + $"entity Pass {{ id: Int @primary; hall: Int; row: Int; {seat} }}"
        );

        await Assert.That(text).Contains("declare {");
        await Assert.That(text).Contains("\"seat_column\" holds the part column, which is gone.");
    }

    [Test]
    public async Task Entities_whose_key_went_with_another_come_back_once_their_columns_are_gone()
    {
        const string Entities =
            "entity Seat { row: Int; column: Int; rules { primary(row, column) } } "
            + "entity Spot { seat: Seat; day: Int; rules { primary(seat, day) } } "
            + "entity Pass { id: Int @primary; spot: Spot? }";

        var text = Created(
            [
                "create module m; "
                    + Entities
                        .Replace("} entity ", "}; create entity ")
                        .Replace("entity Seat", "create entity Seat"),
                "module m; keep entity Pass; keep entity Spot; drop entity Seat",
            ],
            "module m; " + Entities
        );

        await Assert
            .That(text)
            .Contains(
                "`Spot.seat` referred to a Seat that was dropped: its columns have to go first, with their data."
            );

        await Assert.That(text).Contains("`Pass` waits for `Spot`");
        await Assert.That(text).DoesNotContain("restore");
    }

    [Test]
    public async Task A_key_that_a_blocked_entity_refers_to_waits_for_it()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary }; create entity Item { id: Int @primary; owner: Person; old: String? }",
            ],
            "module m; entity Person { id: Uuid @primary } entity Item { id: Int @primary; owner: Person; other: String? @column(\"old\") }"
        );

        await Assert.That(text).Contains("The key of `Person` waits for `Item`");
    }

    // The column holds keys of rows that are gone, which no 'restore' gives to another entity of the name.
    [Test]
    public async Task A_column_kept_of_a_reference_to_a_dropped_entity_has_to_go_first()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary }; create entity Item { id: Int @primary; owner: Person? }",
                "module m; alter entity Item { keep owner }",
                "module m; drop entity Person",
            ],
            "module m; entity Person { id: Int @primary } entity Item { id: Int @primary; owner: Person? }"
        );

        await Assert.That(text).Contains("alter entity Item { drop owner }");
        await Assert.That(text).DoesNotContain("restore");
    }

    // Only a 'declare' may restore a reference to another entity than the one it is of.
    [Test]
    public async Task A_kept_reference_whose_name_means_another_entity_comes_back_in_a_declare()
    {
        var text = Created(
            [
                "create module m; create entity Person { id: Int @primary }; create entity Item { id: Int @primary; owner: Person? }",
                "module m; alter entity Item { keep owner }; rename entity Person to Client",
            ],
            "module m; entity Client { id: Int @primary } entity Person { id: Int @primary } entity Item { id: Int @primary; owner: Person? }"
        );

        await Assert.That(text).Contains("declare {");
        await Assert.That(text).Contains("restore owner: Person?");
        await Assert.That(text).Contains("todo");
    }

    // 035: an alias is gone after the parser, and one file declares it for every file of its module.
    [Test]
    public async Task An_alias_of_another_file_is_written_as_the_type_it_names()
    {
        const string rows =
            "entity Person { id: Int @primary } entity Tag { id: Int @primary; item: Item? }";

        var aliased = Created(
            [],
            "module m; scalar Brief extending String @max_length(3); "
                + "entity Item { id: Int @primary; price: Money?; code: Code; owner: Who?; tags: Tags } "
                + rows,
            "module m; alias Money = Decimal; alias Code = Brief; alias Who = Person; alias Tags = Set<Tag>"
        );

        var written = Created(
            [],
            "module m; entity Item { id: Int @primary; price: Decimal?; code: String @max_length(3); "
                + "owner: Person?; tags: Set<Tag> } "
                + rows
        );

        await Assert.That(aliased).IsEqualTo(written);
        await Assert.That(aliased).DoesNotContain("Money");
    }

    [Test]
    public async Task A_member_that_a_trait_gains_is_added_to_each_entity_that_extends_it()
    {
        const string entities =
            " entity Item extending Audited { id: Int @primary } "
            + "entity Note extending Audited { id: Int @primary }";

        var first = Created(
            [],
            "module m; trait Audited { code: String? @max_length(3) }" + entities
        );

        await Assert
            .That(first)
            .IsEqualTo(
                Created(
                    [],
                    "module m; entity Item { code: String? @max_length(3); id: Int @primary } "
                        + "entity Note { code: String? @max_length(3); id: Int @primary }"
                )
            );

        var second = Created(
            [first],
            "module m; trait Audited { code: String? @max_length(3); seen: DateTime? @unique }"
                + entities
        );

        await Assert.That(second).Contains("alter entity Item {");
        await Assert.That(second).Contains("alter entity Note {");
        await Assert.That(second.Split("add seen: DateTime? @unique").Length).IsEqualTo(3);
    }

    // 034: the options of a collection are of no column.
    [Test]
    public async Task The_options_of_a_collection_write_nothing()
    {
        const string line =
            " entity Line { id: Int @primary; position: Int; code: String @unique; bill: Bill? }";

        var first = Created(
            [],
            "module m; entity Bill { id: Int @primary; lines: Set<Line> }" + line
        );

        await Assert
            .That(first)
            .IsEqualTo(Created([], "module m; entity Bill { id: Int @primary }" + line));

        foreach (
            var collection in new[]
            {
                "List<Line>(order: [position desc, code])",
                "List<Line>(index: position)",
                "List<Line>(index: position, start: 1, owner: bill)",
                "Map<String, Line>(key: code)",
                "Bag<Line>(owner: bill)",
            }
        )
        {
            var next = Created(
                [first],
                $"module m; entity Bill {{ id: Int @primary; lines: {collection} }}" + line
            );

            await Assert.That(next).IsEqualTo("");
        }
    }

    // The kept tables of a module move with it, onto whatever the schema already holds.
    [Test]
    public async Task A_module_whose_kept_table_would_land_on_a_kept_one_stays()
    {
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; module n; create entity P { id: Int @primary }; create entity R { id: Int @primary }",
                "module m; keep entity P; module n; keep entity P",
            ],
            "module m @schema(\"s\")",
            "module n @schema(\"s\"); entity R { id: Int @primary }"
        );

        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).Contains("the table of the kept `m.P`");
        await Assert.That(text).DoesNotContain("alter @schema");
    }

    [Test]
    public async Task A_module_whose_kept_table_would_land_on_a_live_one_stays()
    {
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; module n; create entity P { id: Int @primary }; create entity R { id: Int @primary }",
                "module n; keep entity P",
            ],
            "module m @schema(\"s\"); entity P { id: Int @primary }",
            "module n @schema(\"s\"); entity R { id: Int @primary }"
        );

        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).DoesNotContain("alter @schema");
    }

    [Test]
    public async Task A_kept_module_comes_back_where_it_was_when_its_tables_cannot_move()
    {
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; module n; create entity P { id: Int @primary }",
                "module n; keep entity P; keep module n",
            ],
            "module m @schema(\"s\"); entity P { id: Int @primary }",
            "module n @schema(\"s\"); entity R { id: Int @primary }"
        );

        await Assert.That(text).Contains("restore module n");
        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).DoesNotContain("alter @schema");
    }

    // Each move is checked against where the moves before it left the tables.
    [Test]
    public async Task A_module_stays_when_a_move_before_it_takes_a_kept_table_where_it_goes()
    {
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; create entity Q { id: Int @primary }; module n; create entity P { id: Int @primary }",
                "module m; keep entity P",
            ],
            "module m @schema(\"x\"); entity Q { id: Int @primary }",
            "module n @schema(\"x\"); entity P { id: Int @primary }"
        );

        await Assert.That(text).Contains("alter module m @schema(\"x\")");
        await Assert.That(text).DoesNotContain("alter module n @schema(\"x\")");
        await Assert.That(text).Contains("would take the table of the kept `m.P`");
    }

    [Test]
    public async Task A_module_takes_the_schema_that_a_kept_table_left_in_a_move_before_it()
    {
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; create entity Q { id: Int @primary }; module n; create entity P { id: Int @primary }",
                "module m; keep entity P",
            ],
            "module m @schema(\"x\"); entity Q { id: Int @primary }",
            "module n @schema(\"s\"); entity P { id: Int @primary }"
        );

        await Assert.That(text).Contains("alter module n @schema(\"s\")");
        await Assert.That(text).DoesNotContain("todo");
    }

    // Modules move before any table is renamed, so a table that leaves later is still in the way of a kept one.
    [Test]
    public async Task A_module_with_a_kept_table_waits_for_a_table_that_is_renamed_after_it()
    {
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; module n; create entity P { id: Int @primary }; create entity R { id: Int @primary }",
                "module n; keep entity P",
            ],
            "module m @schema(\"s\"); @table(\"q\") entity P { id: Int @primary }",
            "module n @schema(\"s\"); entity R { id: Int @primary }"
        );

        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).DoesNotContain("alter module n @schema(\"s\")");
        await Assert.That(text).Contains("alter @table(\"q\") entity P");
    }

    [Test]
    [Arguments("module m; keep entity P")]
    [Arguments("module m; keep entity P; module n; keep entity P")]
    public async Task Modules_that_exchange_their_schemas_with_kept_tables_of_one_name_replay(
        string kept
    )
    {
        // Created refuses what does not replay.
        var text = Created(
            [
                "create module m @schema(\"s\"); create module n @schema(\"u\"); module m; create entity P { id: Int @primary }; create entity Q { id: Int @primary }; module n; create entity P { id: Int @primary }; create entity R { id: Int @primary }",
                kept,
            ],
            "module m @schema(\"u\"); entity Q { id: Int @primary }",
            "module n @schema(\"s\"); entity R { id: Int @primary }"
                + (kept.Contains("module n") ? "" : " entity P { id: Int @primary }")
        );

        await Assert.That(text.Length).IsGreaterThan(0);
    }

    // An exchange is two statements that only make sense together: the replay takes them, and apply renames through a
    // name aside, so the rows stay with their entity (specs/031).
    [Test]
    [Arguments(2)]
    [Arguments(3)]
    public async Task Tables_that_exchange_their_names_are_written_one_after_the_other(int count)
    {
        var first = Created([], Tables(count, shift: 0));

        var text = Created([first], Tables(count, shift: 1));

        await Assert.That(text.Split("alter @table(").Length).IsEqualTo(count + 1);
        await Assert.That(text).DoesNotContain("todo");
    }

    [Test]
    [Arguments(2)]
    [Arguments(3)]
    public async Task Modules_that_exchange_their_schemas_are_written_one_after_the_other(int count)
    {
        var first = Created([], Modules(count, shift: 0));

        var text = Created([first], Modules(count, shift: 1));

        await Assert.That(text.Split(" @schema(").Length).IsEqualTo(count + 1);
        await Assert.That(text).DoesNotContain("todo");
    }

    // Entity 'E0' has the table 't0', 'E1' has 't1', and so on, each moved on by the shift.
    private static string Tables(int count, int shift) =>
        "module m; "
        + string.Join(
            " ",
            Enumerable
                .Range(0, count)
                .Select(x =>
                    $"@table(\"t{(x + shift) % count}\") entity E{x} {{ id: Int @primary }}"
                )
        );

    // One file to a module, each with a table of the same name.
    private static string[] Modules(int count, int shift) =>
        [
            .. Enumerable
                .Range(0, count)
                .Select(x =>
                    $"module m{x} @schema(\"s{(x + shift) % count}\"); entity Item {{ id: Int @primary }}"
                ),
        ];

    private const string KeyedSchema =
        "create module m; create entity K { id: Int @primary }; create entity A { id: Int @primary }; "
        + "create entity B { id: Int @primary; x: A }";

    private const string Rekeyed =
        "module m; entity K { id: String @primary } entity A { id: Int @primary } "
        + "entity B { id: Int @primary; x: N } ";

    [Test]
    public async Task A_new_entity_that_a_declared_reference_points_to_is_created_in_the_declare()
    {
        var text = Created(
            [KeyedSchema],
            Rekeyed
                + "entity N { id: Int @primary; m: M } entity M { id: Int @primary; k: K } "
                + "entity Apart { id: Int @primary; k: K }"
        );

        var run = text.IndexOf("} run {", StringComparison.Ordinal);

        await Assert.That(Place("create entity N {")).IsBetween(0, run);
        await Assert.That(Place("create entity M {")).IsBetween(0, run);
        await Assert.That(Place("create entity Apart {")).IsGreaterThan(run);

        await Assert
            .That(text)
            .Contains(
                "# Nothing here runs by itself: the SQL also creates the tables of these new entities, with their\n"
                    + "# keys: N, M."
            );

        int Place(string statement) => text.IndexOf(statement, StringComparison.Ordinal);
    }

    [Test]
    public async Task Kept_member_back_required_and_unique_is_restored_in_three_steps()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String @unique;"), "module m; alter entity Item { keep note }"],
                    Head + "note: String @unique; }"
                )
            )
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  // The column comes back with its data; rows written meanwhile hold no value.
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  restore note: String? @unique
                }

                // Give each row that exists its own value before the members below are required.
                todo

                alter entity Item {
                  alter note: String @unique
                }

                """
            );
    }

    // A constraint that the column did not have may refuse rows that are there.
    [Test]
    [Arguments(
        "a: String?;",
        "// Rows that exist may not satisfy this; apply fails then (ORM244).\n  "
    )]
    [Arguments("a: String? @unique;", "")]
    public async Task Made_required_with_unique_takes_three_steps(string before, string warning)
    {
        await Assert
            .That(Created(From(before), Head + "a: String @unique; }"))
            .IsEqualTo(
                """
                module m

                alter entity Item {
                  alter a: String? @unique
                }

                // Give each row that exists its own value before the members below are required.
                todo

                alter entity Item {
                  alter a: String @unique
                }

                """.Replace(
                    "  alter a: String? @unique",
                    "  " + warning + "alter a: String? @unique"
                )
            );
    }

    [Test]
    [Arguments("note: String @default(\"x\");", "note: String @default(\"x\"); }")]
    [Arguments("note: Int @concurrency;", "note: Int @concurrency; }")]
    public async Task The_rows_of_a_kept_member_with_a_default_hold_it(string before, string after)
    {
        var text = Created(
            [.. From(before), "module m; alter entity Item { keep note }"],
            Head + after
        );

        await Assert.That(text).Contains("rows written meanwhile hold its default.");
    }
}
