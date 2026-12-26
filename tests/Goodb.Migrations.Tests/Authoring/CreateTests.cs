using System;
using System.Linq;
using System.Threading.Tasks;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// One test per row of "What `create` writes" (specs/031), named after it.
public class CreateTests
{
    private const string Head = "module m; entity Item { @primary id: Int; ";

    private const string Created1 = "create module m; create entity Item { @primary id: Int; ";

    private static string[] From(string members) => [Created1 + members + " }"];

    [Test]
    public async Task New_module_entity_optional_member_or_reference_is_written_as_it_is()
    {
        await Assert
            .That(
                Created(
                    [],
                    Head + "owner: Person?; note: String?; } entity Person { @primary id: Int; }"
                )
            )
            .IsEqualTo(
                """
                create module m;

                create entity Item {
                  @primary id: Int;
                  note: String?;
                  owner: Person?;
                }

                create entity Person {
                  @primary id: Int;
                }

                """
            );

        await Assert
            .That(
                Created(
                    From(""),
                    Head + "owner: Person?; note: String?; } entity Person { @primary id: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                create entity Person {
                  @primary id: Int;
                }

                alter entity Item {
                  add note: String?;
                  add owner: Person?;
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
                    From("a: String; b: Int; @max_length(10) c: String; @min(5) d: Int;"),
                    Head + "a: String?; b: Long; @max_length(20) c: String; @min(1) d: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  alter a: String?;
                  alter b: Long;
                  alter @max_length(20) c: String;
                  alter @min(1) d: Int;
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
                        "create module m; create @unique(a, b) @check(a != b, name: \"apart\") entity Item { @primary id: Int; a: Int; b: Int; @unique c: Int; }",
                    ],
                    Head + "a: Int; b: Int; c: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  remove @unique(a, b);
                  remove @check(name: "apart");
                  alter c: Int;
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
                        "create module m; create entity Item { @primary id: Int; note: String; owner: Person; } create entity Person { @primary id: Int; } create entity Line { @primary id: Int; tag: Tag; } create entity Tag { @primary id: Int; } create module other; create entity Gone { @primary id: Int; }",
                    ],
                    Head + "} entity Unrelated { @primary id: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                create entity Unrelated {
                  @primary id: Int;
                }

                alter entity Item {
                  keep note;           // drop note;
                  // The foreign key of "owner_id" goes; the column and its data stay.
                  keep owner;          // drop owner;
                }

                keep entity Person;  // drop entity Person;

                // Its foreign keys go; the table and its data stay.
                keep entity Line;    // drop entity Line;

                keep entity Tag;     // drop entity Tag;

                module other;

                keep entity Gone;    // drop entity Gone;

                keep module other;   // drop module other;

                """
            );
    }

    [Test]
    public async Task Kept_member_back_optional_of_the_same_type_is_restored_with_a_warning()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String?;"), "module m; alter entity Item { keep note; }"],
                    Head + "note: String?; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  // The column comes back with the data it was kept with, which may be out of date.
                  restore note: String?;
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
                    [
                        .. From("@unique note: String;"),
                        "module m; alter entity Item { keep note; }",
                    ],
                    Head + "note: String; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  remove constraint "item_note_key";
                  // The column comes back with its data; rows written meanwhile hold no value.
                  restore note: String = todo;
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
                    [.. From("note: String?;"), "module m; keep entity Item; keep module m;"],
                    Head + "other: Int?; }"
                )
            )
            .IsEqualTo(
                """
                // The database schema that was kept comes back.
                restore module m;

                module m;

                // The entity comes back with its rows, which may be out of date.
                restore entity Item;

                alter entity Item {
                  add other: Int?;
                  keep note;           // drop note;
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
                        "create module app; create entity Order { @primary id: Int; coupon: Coupon?; } create entity Coupon { @primary id: Int; }",
                        "module app; alter entity Order { keep coupon; }",
                    ],
                    "module app; entity Order { @primary id: Int; coupon: Coupon?; } entity Coupon { @primary id: Int; }"
                )
            )
            .IsEqualTo(
                """
                module app;

                alter entity Order {
                  // The foreign key of "coupon_id" comes back: rows may refer to a Coupon that is gone. Find them with
                  // PostgreSQL: SELECT child.* FROM "app"."order" AS child LEFT JOIN "app"."coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
                  // SQLite:     SELECT child.* FROM "app.order" AS child LEFT JOIN "app.coupon" AS parent ON parent."id" = child."coupon_id" WHERE child."coupon_id" IS NOT NULL AND parent."id" IS NULL;
                  restore coupon: Coupon?;
                }

                """
            );
    }

    [Test]
    public async Task Kept_member_back_with_a_type_that_does_not_widen_is_declared()
    {
        await Assert
            .That(
                Created(
                    [.. From("note: String?;"), "module m; alter entity Item { keep note; }"],
                    Head + "note: Int?; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                # create cannot write this change. Replace `todo` by the SQL of each database, or leave `run {}`
                # if every database already has it (see `migration mark`).
                declare {
                  alter entity Item {
                    // The column comes back with the data it was kept with, which may be out of date.
                    restore note: Int?;
                  }
                } run {
                  todo;
                }

                """
            );
    }

    [Test]
    public async Task Changed_column_table_or_schema_is_altered()
    {
        await Assert
            .That(
                Created(
                    From("note: String?;"),
                    "@schema(\"s\") module m; @table(\"things\") entity Item { @primary id: Int; @column(\"text\") note: String?; }"
                )
            )
            .IsEqualTo(
                """
                alter @schema("s") module m;

                module m;

                alter @table("things") entity Item;

                alter entity Item {
                  alter @column("text") note: String?;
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
                    From("a: Int; b: Int; @max_length(20) c: String; d: Int;"),
                    "module m; @unique(a, b) @check(a < b) entity Item { @primary id: Int; a: Int; b: Int; @max_length(10) c: String; @unique d: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  alter @max_length(10) c: String;
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  alter @unique d: Int;
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add @unique(a, b);
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add @check(a < b);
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
                module m;

                alter entity Item {
                  // Is `email` the old `mail`? Then write this instead of the `add` and the `keep`:
                  // rename mail to email;
                  add email: String?;
                  keep mail;           // drop mail;
                }

                """
            );
    }

    [Test]
    public async Task The_same_over_one_column_is_todo()
    {
        await Assert
            .That(Created(From("mail: String?;"), Head + "@column(\"mail\") email: String?; }"))
            .IsEqualTo(
                """
                module m;

                // `Item.email` takes the column "mail" of `mail`: decide between a rename and another column.
                // alter entity Item { rename mail to email; }
                todo;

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
                module m;

                alter entity Item {
                  // Rows that exist may hold no value; give them one.
                  alter a: String = todo;
                  // Existing rows need a value, or make it optional: `b: Int?`.
                  add b: Int = todo;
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
                    Head + "@default(\"open\") a: String; @concurrency version: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  add @default("open") a: String;
                  add @concurrency version: Int;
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
                    From("@default(1) a: Int; @default(2) b: Int; c: Int; @concurrency d: Int;"),
                    Head + "@default(3) a: Int; b: Int; @default(4) c: Int; d: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  alter @default(3) a: Int;
                  alter b: Int;
                  alter @default(4) c: Int;
                  alter d: Int;
                }

                """
            );
    }

    [Test]
    public async Task Generated_added_or_removed_is_declared()
    {
        await Assert
            .That(Created(From(""), "module m; entity Item { @primary @generated id: Int; }"))
            .IsEqualTo(
                """
                module m;

                # create cannot write this change. Replace `todo` by the SQL of each database, or leave `run {}`
                # if every database already has it (see `migration mark`).
                declare {
                  alter entity Item {
                    alter @primary @generated id: Int;
                  }
                } run {
                  todo;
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
                        "create module m; create @unique(a, b) entity Item { @primary id: Int; a: Int; b: Int; @unique c: Int; }",
                    ],
                    "module m; @unique(a, b, name: \"pair\") entity Item { @primary id: Int; a: Int; b: Int; @unique(name: \"one\") c: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  remove @unique(a, b);
                  alter @unique(name: "one") c: Int;
                  add @unique(a, b, name: "pair");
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
                    "module m; @table(\"item\") entity Thing { @primary id: Int; } entity Line { @primary id: Int; thing: Thing; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                // `Thing` has the table of `Item`: if it is the same entity, write this instead.
                // rename entity Item to Thing;
                todo;

                // `Line` waits for `Thing`, which is not written yet.
                todo;

                """
            );
    }

    // A blocked entity keeps its table where it is, and so the names of its kept columns there.
    [Test]
    public async Task A_name_that_a_column_of_a_blocked_entity_keeps_is_taken_in_the_schema_it_is_in()
    {
        var text = Created(
            [
                "create module m; create entity Item { @primary id: Int; @unique(name: \"held\") code: Int?; a: Int?; }",
                "module m; alter entity Item { keep code; }",
            ],
            "module m; @table(schema: \"other\") entity Item { @primary id: Int; @column(\"a\") b: Int?; }"
                + " entity Note { @primary id: Int; @unique(name: \"held\") text: Int?; }"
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
                "create module m; create entity Item { @primary id: Int; @unique(name: \"held\") code: Int?; a: Int?; }",
            ],
            "module m; @table(schema: \"other\") entity Item { @primary id: Int; @column(\"a\") b: Int?; }"
                + " @table(schema: \"other\") entity Note { @primary id: Int; @unique(name: \"held\") text: Int?; }"
        );

        await Assert.That(text).Contains("entity Note {");
    }

    [Test]
    public async Task A_member_over_the_column_of_another_that_left_is_todo()
    {
        await Assert
            .That(Created(From("a: String?; b: Int?;"), Head + "@column(\"a\") b: Int?; }"))
            .IsEqualTo(
                """
                module m;

                // `Item.b` takes the column "a" of `a`: decide between a rename and another column.
                // alter entity Item { rename a to b; }
                todo;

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
                        "create module m; create entity Item { @primary id: Int; } create entity Person { @primary id: Int; }",
                    ],
                    "module m; @unique(owner) entity Item { @primary id: Int; @unique code: String; owner: Person; } entity Person { @primary id: Int; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  add @unique code: String?;
                  add owner: Person?;
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  add @unique(owner);
                }

                // Give each row that exists its own value before the members below are required.
                todo;

                alter entity Item {
                  alter @unique code: String;
                  alter owner: Person;
                  add @unique(owner);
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
                        + "@unique @default(\"open\") a: String; @unique @concurrency version: Int; "
                        + "@unique @default(\"open\") note: String?; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  add @unique a: String?;
                  add @unique version: Int?;
                  add @unique note: String?;
                }

                // Give each row that exists its own value before the members below are required.
                todo;

                alter entity Item {
                  alter @default("open") @unique a: String;
                  alter @concurrency @unique version: Int;
                  alter @default("open") @unique note: String?;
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
                    ["create module m; create entity K { @primary id: Int; }"],
                    "module m; entity A { @primary id: Int; } entity C { @primary id: Int; b: B; } "
                        + "entity B { @primary id: Int; k: K; c: C?; } entity K { @primary id: String; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                create entity A {
                  @primary id: Int;
                }

                # create cannot write this change. Replace `todo` by the SQL of each database, or leave `run {}`
                # if every database already has it (see `migration mark`).
                declare {
                  alter entity K {
                    alter @primary id: String;
                  }
                } run {
                  todo;
                }

                create entity C {
                  @primary id: Int;
                  b: B;
                }

                create entity B {
                  @primary id: Int;
                  k: K;
                  c: C?;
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
                        "create module m; create entity Customer { @primary id: Int; a: String?; } create entity Order { @primary id: Int; customer: Customer; }",
                    ],
                    "module m; entity Customer { @primary id: Uuid; a: Int?; } entity Order { @primary id: Int; customer: Customer; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                # create cannot write this change. Replace `todo` by the SQL of each database, or leave `run {}`
                # if every database already has it (see `migration mark`).
                declare {
                  alter entity Customer {
                    alter @primary id: Uuid;
                    alter a: Int?;
                  }
                  alter entity Order {
                    alter customer: Customer;
                  }
                } run {
                  todo;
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
            "create module shop; create entity Customer { @primary id: Int; @unique mail: String; notes: String?; fax: String?; }";

        await Assert
            .That(
                Created(
                    [First],
                    "module shop; entity Customer { @primary id: Int; @unique mail: String; phone: String; } entity Order { @primary id: Int; customer: Customer; }"
                )
            )
            .IsEqualTo(
                """
                module shop;

                create entity Order {
                  @primary id: Int;
                  customer: Customer;
                }

                alter entity Customer {
                  // Existing rows need a value, or make it optional: `phone: String?`.
                  add phone: String = todo;
                  keep notes;          // drop notes;
                  keep fax;            // drop fax;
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
                    "module m; entity Team { @primary id: Int; lead: User?; } entity User { @primary id: Int; team: Team; }"
                )
            )
            .Contains("lead: User?;");
    }

    [Test]
    public async Task A_kept_entity_that_comes_back_has_the_query_of_each_of_its_references()
    {
        var text = Created(
            [
                "create module m; create entity Item { @primary id: Int; owner: Person?; } create entity Person { @primary id: Int; }",
                "module m; keep entity Item;",
            ],
            "module m; entity Item { @primary id: Int; owner: Person?; } entity Person { @primary id: Int; }"
        );

        await Assert.That(text).Contains("// PostgreSQL: SELECT child.* FROM \"m\".\"item\"");
        await Assert.That(text).Contains("// SQLite:     SELECT child.* FROM \"m.item\"");
        await Assert.That(text).Contains("restore entity Item;");
    }

    // SQLite has no case in the names of tables, so the two are one table there.
    [Test]
    public async Task A_new_table_that_differs_in_case_alone_from_a_gone_one_is_todo()
    {
        await Assert
            .That(
                Created(
                    ["create module m; create @table(\"things\") entity Old { @primary id: Int; }"],
                    "module m; @table(\"Things\") entity New { @primary id: Int; }"
                )
            )
            .Contains("// rename entity Old to New;");
    }

    [Test]
    public async Task The_tables_of_a_module_that_cannot_move_stay_taken()
    {
        var text = Created(
            [
                "create module a; create entity X { @primary id: Int; } create @schema(\"s\") module b; create entity X { @primary id: Int; }",
                "module b; keep entity X;",
            ],
            "@schema(\"s\") module a; entity X { @primary id: Int; }",
            "@schema(\"a\") module c; entity X { @primary id: Int; }"
        );

        await Assert.That(text).Contains("// `X` has the table of `a.X`");
        await Assert.That(text).DoesNotContain("create entity X");
    }

    [Test]
    public async Task A_module_that_takes_the_schema_of_one_that_leaves_it_is_written_after_it()
    {
        string[] migrations =
        [
            "create module a; create entity X { @primary id: Int; } create @schema(\"s\") module b; create entity X { @primary id: Int; }",
        ];

        var text = Created(
            migrations,
            "@schema(\"s\") module a; entity X { @primary id: Int; }",
            "@schema(\"t\") module b; entity X { @primary id: Int; }"
        );

        var leaving = text.IndexOf("alter @schema(\"t\") module b;", StringComparison.Ordinal);
        var taking = text.IndexOf("alter @schema(\"s\") module a;", StringComparison.Ordinal);

        await Assert.That(leaving).IsGreaterThanOrEqualTo(0);
        await Assert.That(taking).IsGreaterThan(leaving);
    }

    [Test]
    public async Task A_table_is_taken_after_the_one_that_has_it_leaves()
    {
        var text = Created(
            [
                "create module m; create @table(\"a\") entity A { @primary id: Int; } create @table(\"b\") entity B { @primary id: Int; }",
            ],
            "module m; @table(\"b\") entity A { @primary id: Int; } @table(\"c\") entity B { @primary id: Int; }"
        );

        var leaving = text.IndexOf("alter @table(\"c\") entity B;", StringComparison.Ordinal);
        var taking = text.IndexOf("alter @table(\"b\") entity A;", StringComparison.Ordinal);

        await Assert.That(leaving).IsGreaterThanOrEqualTo(0);
        await Assert.That(taking).IsGreaterThan(leaving);
    }

    [Test]
    public async Task An_entity_is_kept_before_the_one_it_refers_to()
    {
        var text = Created(
            [
                "create module m; create entity Person { @primary id: Int; } create entity Item { @primary id: Int; owner: Person; }",
            ],
            "module m;"
        );

        var referrer = text.IndexOf("keep entity Item;", StringComparison.Ordinal);
        var referred = text.IndexOf("keep entity Person;", StringComparison.Ordinal);

        await Assert.That(referrer).IsGreaterThanOrEqualTo(0);
        await Assert.That(referred).IsGreaterThan(referrer);
    }

    [Test]
    public async Task A_kept_reference_to_a_dropped_entity_is_todo()
    {
        var text = Created(
            [
                "create module m; create entity Person { @primary id: Int; } create entity Item { @primary id: Int; owner: Person?; }",
                "module m; keep entity Item; drop entity Person;",
            ],
            "module m; entity Item { @primary id: Int; }"
        );

        await Assert.That(text).Contains("referred to a Person that was dropped");
        await Assert.That(text).DoesNotContain("restore entity Item;");
    }

    [Test]
    public async Task A_kept_reference_to_an_entity_that_loses_its_key_is_todo()
    {
        var text = Created(
            [
                "create module m; create entity Person { @primary id: Int; } create entity Item { @primary id: Int; owner: Person?; }",
                "module m; keep entity Item;",
            ],
            "module m; entity Person { id: Int; } entity Item { @primary id: Int; }"
        );

        await Assert.That(text).Contains("which has no key of one member");
        await Assert.That(text).DoesNotContain("restore entity Item;");
    }

    [Test]
    public async Task A_key_that_a_blocked_entity_refers_to_waits_for_it()
    {
        var text = Created(
            [
                "create module m; create entity Person { @primary id: Int; } create entity Item { @primary id: Int; owner: Person; old: String?; }",
            ],
            "module m; entity Person { @primary id: Uuid; } entity Item { @primary id: Int; owner: Person; @column(\"old\") other: String?; }"
        );

        await Assert.That(text).Contains("The key of `Person` waits for `Item`");
    }

    // The column holds keys of rows that are gone, which no 'restore' gives to another entity of the name.
    [Test]
    public async Task A_column_kept_of_a_reference_to_a_dropped_entity_has_to_go_first()
    {
        var text = Created(
            [
                "create module m; create entity Person { @primary id: Int; } create entity Item { @primary id: Int; owner: Person?; }",
                "module m; alter entity Item { keep owner; }",
                "module m; drop entity Person;",
            ],
            "module m; entity Person { @primary id: Int; } entity Item { @primary id: Int; owner: Person?; }"
        );

        await Assert.That(text).Contains("alter entity Item { drop owner; }");
        await Assert.That(text).DoesNotContain("restore");
    }

    // Only a 'declare' may restore a reference to another entity than the one it is of.
    [Test]
    public async Task A_kept_reference_whose_name_means_another_entity_comes_back_in_a_declare()
    {
        var text = Created(
            [
                "create module m; create entity Person { @primary id: Int; } create entity Item { @primary id: Int; owner: Person?; }",
                "module m; alter entity Item { keep owner; } rename entity Person to Client;",
            ],
            "module m; entity Client { @primary id: Int; } entity Person { @primary id: Int; } entity Item { @primary id: Int; owner: Person?; }"
        );

        await Assert.That(text).Contains("declare {");
        await Assert.That(text).Contains("restore owner: Person?;");
        await Assert.That(text).Contains("todo;");
    }

    // 035: an alias is gone after the parser, and one file declares it for every file of its module.
    [Test]
    public async Task An_alias_of_another_file_is_written_as_the_type_it_names()
    {
        const string rows =
            "entity Person { @primary id: Int; } entity Tag { @primary id: Int; item: Item?; }";

        var aliased = Created(
            [],
            "module m; @max_length(3) scalar Brief extending String; "
                + "entity Item { @primary id: Int; price: Money?; code: Code; owner: Who?; tags: Tags; } "
                + rows,
            "module m; alias Money = Decimal; alias Code = Brief; alias Who = Person; alias Tags = Set<Tag>;"
        );

        var written = Created(
            [],
            "module m; entity Item { @primary id: Int; price: Decimal?; @max_length(3) code: String; "
                + "owner: Person?; tags: Set<Tag>; } "
                + rows
        );

        await Assert.That(aliased).IsEqualTo(written);
        await Assert.That(aliased).DoesNotContain("Money");
    }

    [Test]
    public async Task A_member_that_a_trait_gains_is_added_to_each_entity_that_extends_it()
    {
        const string entities =
            " entity Item extending Audited { @primary id: Int; } "
            + "entity Note extending Audited { @primary id: Int; }";

        var first = Created(
            [],
            "module m; trait Audited { @max_length(3) code: String?; }" + entities
        );

        await Assert
            .That(first)
            .IsEqualTo(
                Created(
                    [],
                    "module m; entity Item { @max_length(3) code: String?; @primary id: Int; } "
                        + "entity Note { @max_length(3) code: String?; @primary id: Int; }"
                )
            );

        var second = Created(
            [first],
            "module m; trait Audited { @max_length(3) code: String?; @unique seen: DateTime?; }"
                + entities
        );

        await Assert.That(second).Contains("alter entity Item {");
        await Assert.That(second).Contains("alter entity Note {");
        await Assert.That(second.Split("add @unique seen: DateTime?;").Length).IsEqualTo(3);
    }

    // 034: the options of a collection are of no column.
    [Test]
    public async Task The_options_of_a_collection_write_nothing()
    {
        const string line =
            " entity Line { @primary id: Int; position: Int; @unique code: String; bill: Bill?; }";

        var first = Created(
            [],
            "module m; entity Bill { @primary id: Int; lines: Set<Line>; }" + line
        );

        await Assert
            .That(first)
            .IsEqualTo(Created([], "module m; entity Bill { @primary id: Int; }" + line));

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
                $"module m; entity Bill {{ @primary id: Int; lines: {collection}; }}" + line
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
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } module n; create entity P { @primary id: Int; } create entity R { @primary id: Int; }",
                "module m; keep entity P; module n; keep entity P;",
            ],
            "@schema(\"s\") module m;",
            "@schema(\"s\") module n; entity R { @primary id: Int; }"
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
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } module n; create entity P { @primary id: Int; } create entity R { @primary id: Int; }",
                "module n; keep entity P;",
            ],
            "@schema(\"s\") module m; entity P { @primary id: Int; }",
            "@schema(\"s\") module n; entity R { @primary id: Int; }"
        );

        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).DoesNotContain("alter @schema");
    }

    [Test]
    public async Task A_kept_module_comes_back_where_it_was_when_its_tables_cannot_move()
    {
        var text = Created(
            [
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } module n; create entity P { @primary id: Int; }",
                "module n; keep entity P; keep module n;",
            ],
            "@schema(\"s\") module m; entity P { @primary id: Int; }",
            "@schema(\"s\") module n; entity R { @primary id: Int; }"
        );

        await Assert.That(text).Contains("restore module n;");
        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).DoesNotContain("alter @schema");
    }

    // Each move is checked against where the moves before it left the tables.
    [Test]
    public async Task A_module_stays_when_a_move_before_it_takes_a_kept_table_where_it_goes()
    {
        var text = Created(
            [
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } create entity Q { @primary id: Int; } module n; create entity P { @primary id: Int; }",
                "module m; keep entity P;",
            ],
            "@schema(\"x\") module m; entity Q { @primary id: Int; }",
            "@schema(\"x\") module n; entity P { @primary id: Int; }"
        );

        await Assert.That(text).Contains("alter @schema(\"x\") module m;");
        await Assert.That(text).DoesNotContain("alter @schema(\"x\") module n;");
        await Assert.That(text).Contains("would take the table of the kept `m.P`");
    }

    [Test]
    public async Task A_module_takes_the_schema_that_a_kept_table_left_in_a_move_before_it()
    {
        var text = Created(
            [
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } create entity Q { @primary id: Int; } module n; create entity P { @primary id: Int; }",
                "module m; keep entity P;",
            ],
            "@schema(\"x\") module m; entity Q { @primary id: Int; }",
            "@schema(\"s\") module n; entity P { @primary id: Int; }"
        );

        await Assert.That(text).Contains("alter @schema(\"s\") module n;");
        await Assert.That(text).DoesNotContain("todo;");
    }

    // Modules move before any table is renamed, so a table that leaves later is still in the way of a kept one.
    [Test]
    public async Task A_module_with_a_kept_table_waits_for_a_table_that_is_renamed_after_it()
    {
        var text = Created(
            [
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } module n; create entity P { @primary id: Int; } create entity R { @primary id: Int; }",
                "module n; keep entity P;",
            ],
            "@schema(\"s\") module m; @table(\"q\") entity P { @primary id: Int; }",
            "@schema(\"s\") module n; entity R { @primary id: Int; }"
        );

        await Assert.That(text).Contains("cannot move to the schema \"s\"");
        await Assert.That(text).DoesNotContain("alter @schema(\"s\") module n;");
        await Assert.That(text).Contains("alter @table(\"q\") entity P;");
    }

    [Test]
    [Arguments("module m; keep entity P;")]
    [Arguments("module m; keep entity P; module n; keep entity P;")]
    public async Task Modules_that_exchange_their_schemas_with_kept_tables_of_one_name_replay(
        string kept
    )
    {
        // Created refuses what does not replay.
        var text = Created(
            [
                "create @schema(\"s\") module m; create @schema(\"u\") module n; module m; create entity P { @primary id: Int; } create entity Q { @primary id: Int; } module n; create entity P { @primary id: Int; } create entity R { @primary id: Int; }",
                kept,
            ],
            "@schema(\"u\") module m; entity Q { @primary id: Int; }",
            "@schema(\"s\") module n; entity R { @primary id: Int; }"
                + (kept.Contains("module n;") ? "" : " entity P { @primary id: Int; }")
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
        await Assert.That(text).DoesNotContain("todo;");
    }

    [Test]
    [Arguments(2)]
    [Arguments(3)]
    public async Task Modules_that_exchange_their_schemas_are_written_one_after_the_other(int count)
    {
        var first = Created([], Modules(count, shift: 0));

        var text = Created([first], Modules(count, shift: 1));

        await Assert.That(text.Split("alter @schema(").Length).IsEqualTo(count + 1);
        await Assert.That(text).DoesNotContain("todo;");
    }

    // Entity 'E0' has the table 't0', 'E1' has 't1', and so on, each moved on by the shift.
    private static string Tables(int count, int shift) =>
        "module m; "
        + string.Join(
            " ",
            Enumerable
                .Range(0, count)
                .Select(x =>
                    $"@table(\"t{(x + shift) % count}\") entity E{x} {{ @primary id: Int; }}"
                )
        );

    // One file to a module, each with a table of the same name.
    private static string[] Modules(int count, int shift) =>
        [
            .. Enumerable
                .Range(0, count)
                .Select(x =>
                    $"@schema(\"s{(x + shift) % count}\") module m{x}; entity Item {{ @primary id: Int; }}"
                ),
        ];

    private const string KeyedSchema =
        "create module m; create entity K { @primary id: Int; } create entity A { @primary id: Int; } "
        + "create entity B { @primary id: Int; x: A; }";

    private const string Rekeyed =
        "module m; entity K { @primary id: String; } entity A { @primary id: Int; } "
        + "entity B { @primary id: Int; x: N; } ";

    [Test]
    public async Task A_new_entity_that_a_declared_reference_points_to_is_created_in_the_declare()
    {
        var text = Created(
            [KeyedSchema],
            Rekeyed
                + "entity N { @primary id: Int; m: M; } entity M { @primary id: Int; k: K; } "
                + "entity Apart { @primary id: Int; k: K; }"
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
                    [
                        .. From("@unique note: String;"),
                        "module m; alter entity Item { keep note; }",
                    ],
                    Head + "@unique note: String; }"
                )
            )
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  // The column comes back with its data; rows written meanwhile hold no value.
                  // Rows that exist may not satisfy this; apply fails then (ORM244).
                  restore @unique note: String?;
                }

                // Give each row that exists its own value before the members below are required.
                todo;

                alter entity Item {
                  alter @unique note: String;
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
    [Arguments("@unique a: String?;", "")]
    public async Task Made_required_with_unique_takes_three_steps(string before, string warning)
    {
        await Assert
            .That(Created(From(before), Head + "@unique a: String; }"))
            .IsEqualTo(
                """
                module m;

                alter entity Item {
                  alter @unique a: String?;
                }

                // Give each row that exists its own value before the members below are required.
                todo;

                alter entity Item {
                  alter @unique a: String;
                }

                """.Replace(
                    "  alter @unique a: String?;",
                    "  " + warning + "alter @unique a: String?;"
                )
            );
    }

    [Test]
    [Arguments("@default(\"x\") note: String;", "@default(\"x\") note: String; }")]
    [Arguments("@concurrency note: Int;", "@concurrency note: Int; }")]
    public async Task The_rows_of_a_kept_member_with_a_default_hold_it(string before, string after)
    {
        var text = Created(
            [.. From(before), "module m; alter entity Item { keep note; }"],
            Head + after
        );

        await Assert.That(text).Contains("rows written meanwhile hold its default.");
    }
}
