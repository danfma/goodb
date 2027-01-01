using Goodb.SourceGeneration.Emit;
using TUnit.Assertions;
using TUnit.Assertions.Enums;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>049: what <c>create</c> writes of an external entity, and how the language replays it.</summary>
public sealed class CreateExternalEntityTests
{
    private const string Platform = "module platform\n";
    private const string Id = "id: Int @primary;";

    private const string External =
        Platform + "external entity Operator { " + Id + " name: String; }";

    private const string Managed = Platform + "entity Operator { " + Id + " name: String; }";

    [Test]
    public async Task A_new_external_entity_is_declared_and_nothing_is_created_for_it()
    {
        var text = Created([], External);

        await Assert.That(text).Contains("external entity Operator {");
        await Assert.That(text).DoesNotContain("create entity");
        await Assert.That(Created([text], External)).DoesNotContain("entity");
    }

    [Test]
    public async Task A_changed_external_entity_is_declared_whole_again()
    {
        var first = Created([], External);
        var changed = Platform + "external entity Operator { " + Id + " title: String; }";

        var second = Created([first], changed);

        await Assert.That(second).Contains("external entity Operator {");
        await Assert.That(second).Contains("title: String");
        await Assert.That(second).DoesNotContain("alter entity");
        await Assert.That(Created([first, second], changed)).DoesNotContain("entity");
    }

    [Test]
    public async Task An_entity_that_becomes_external_is_not_dropped()
    {
        var first = Created([], Managed);

        var second = Created([first], External);

        await Assert.That(second).Contains("external entity Operator {");
        await Assert.That(second).DoesNotContain("drop");
        await Assert.That(second).DoesNotContain("keep");
        await Assert.That(Created([first, second], External)).DoesNotContain("entity");
    }

    [Test]
    public async Task A_kept_entity_that_comes_back_as_external_is_declared_and_not_restored()
    {
        var first = Created([], Managed);
        const string kept = "module platform\nkeep entity Operator\n";

        var third = Created([first, kept], External);

        await Assert.That(third).DoesNotContain("restore");
        await Assert.That(third).Contains("external entity Operator {");
        await Assert.That(Created([first, kept, third], External)).DoesNotContain("entity");
    }

    // 260: a statement between the two would make the foreign key over columns that the 'declare' has yet to give.
    [Test]
    public async Task Nothing_stands_between_the_new_key_of_an_external_entity_and_the_declare_that_follows_it()
    {
        const string before =
            "module m; external entity Seat { code: Int @primary; hall: Int } "
            + "entity Ticket { id: Int @primary; seat: Seat }";

        const string after =
            "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } "
            + "external entity Hall { id: Int @primary } "
            + "@table(\"tickets\") entity Ticket { id: Int @primary; seat: Seat } "
            + "entity Usher { id: Int @primary; hall: Hall } "
            + "entity Stub { id: Int @primary; seat: Seat }";

        var first = Created([], before);
        var second = Created([first], after);

        await Assert
            .That(
                second
                    .Split('\n')
                    .Where(x =>
                        x.Contains("entity") || x.StartsWith("declare", StringComparison.Ordinal)
                    )
            )
            .IsEquivalentTo(
                [
                    "external entity Hall {",
                    "alter @table(\"tickets\") entity Ticket",
                    "create entity Usher {",
                    "external entity Seat {",
                    "declare {",
                    "  alter entity Ticket {",
                    "create entity Stub {",
                ],
                CollectionOrdering.Matching
            );
    }

    // 273: keeping reads the columns from the key that the target has by then, also through the key of another entity.
    [Test]
    [Arguments(
        "",
        new[]
        {
            "alter entity Ticket {",
            "external entity Seat {",
            "declare {",
            "  alter entity Row {",
        }
    )]
    [Arguments(
        "entity Ticket",
        new[]
        {
            "keep entity Ticket",
            "external entity Seat {",
            "declare {",
            "  alter entity Row {",
        }
    )]
    public async Task What_leaves_stands_before_the_new_key_of_an_external_entity(
        string gone,
        string[] lines
    )
    {
        const string row =
            "entity Row { number: Int; seat: Seat; rules { primary(number, seat) } } ";

        var first = Created(
            [],
            "module m; external entity Seat { code: Int @primary; hall: Int } "
                + row
                + "entity Ticket { id: Int @primary; row: Row }"
        );

        var second = Created(
            [first],
            "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } "
                + row
                + (gone.Length > 0 ? "" : "entity Ticket { id: Int @primary }")
        );

        await Assert.That(Statements(second)).IsEquivalentTo(lines, CollectionOrdering.Matching);
    }

    // The key gains a part of an entity that is new too; until that is known, a reference to it looks as it was.
    [Test]
    public async Task What_leaves_stands_before_a_key_that_gains_a_reference_to_a_new_external_entity()
    {
        var first = Created(
            [],
            "module m; external entity Seat { code: Uuid @primary } "
                + "entity Ticket { id: Int @primary; seat: Seat }"
        );

        var second = Created(
            [first],
            "module m; external entity Hall { id: Int @primary } "
                + "external entity Seat { code: Uuid; hall: Hall; rules { primary(hall, code) } }"
        );

        await Assert
            .That(Statements(second))
            .IsEquivalentTo(
                ["keep entity Ticket", "external entity Hall {", "external entity Seat {"],
                CollectionOrdering.Matching
            );
    }

    // The key gains a part of an entity that the module of what leaves did not reach before, and may not reach after.
    [Test]
    [MatrixDataSource]
    public async Task What_leaves_stands_before_a_key_that_gains_a_reference_to_an_entity_of_another_module(
        [Matrix("external ", "")] string word,
        [Matrix("m", "seats")] string seatModule,
        [Matrix(true, false)] bool isTicketGone
    )
    {
        var halls = "module halls; " + word + "entity Hall { id: Int @primary }";
        var prefix = seatModule == "m" ? "" : seatModule + ".";

        string[] Files(string seat, string tickets) =>
            prefix.Length == 0
                ? [halls, "module m; " + seat + " " + tickets]
                : [halls, "module seats; " + seat, "module m; " + tickets];

        var first = Created(
            [],
            Files(
                "external entity Seat { code: Uuid @primary }",
                $"entity Ticket {{ id: Int @primary; seat: {prefix}Seat }}"
            )
        );

        var second = Created(
            [first],
            Files(
                "external entity Seat { code: Uuid; hall: halls.Hall; rules { primary(hall, code) } }",
                isTicketGone ? "" : "entity Ticket { id: Int @primary }"
            )
        );

        await Assert
            .That(Statements(second))
            .IsEquivalentTo(
                [
                    isTicketGone ? "keep entity Ticket" : "alter entity Ticket {",
                    "external entity Seat {",
                ],
                CollectionOrdering.Matching
            );
    }

    // The policy stays until a person removes it, and so does the reference that it reads. What says how stands where it is
    // right once it is followed, which is before the key changes (#299).
    [Test]
    public async Task What_a_policy_holds_is_said_before_the_new_key_of_an_external_entity()
    {
        const string session = "module m; session tenant: Int; ";

        var first = Created(
            [],
            session
                + "external entity Seat { code: Int @primary } "
                + "entity Ticket { id: Int @primary; seat: Seat; rules { "
                + "check(\"seat_id > 0\", language: \"sql\", name: \"positive\"); "
                + "postgres::policy(seat == session.tenant) } }"
        );

        var second = Created(
            [first],
            session
                + "external entity Seat { code: Long @primary } entity Ticket { id: Int @primary }"
        );

        await Assert
            .That(Statements(second))
            .IsEquivalentTo(
                ["alter entity Ticket {", "external entity Seat {"],
                CollectionOrdering.Matching
            );
    }

    // Nothing gives its columns another name or type, in this module or in another, so it stays where it was.
    [Test]
    [Arguments("", "")]
    [Arguments("module other; ", "other.")]
    public async Task What_leaves_an_external_entity_with_the_same_key_stays_after_it(
        string module,
        string prefix
    )
    {
        const string seat = "external entity Seat { code: Int @primary";
        const string own = "module m; ";
        var ticket = $"entity Ticket {{ id: Int @primary; seat: {prefix}Seat }}";

        string[] Files(string external, string entity) =>
            module.Length > 0 ? [module + external, own + entity] : [own + external + " " + entity];

        var first = Created([], Files(seat + " }", ticket));

        var second = Created(
            [first],
            Files(seat + "; hall: Int }", "entity Ticket { id: Int @primary }")
        );

        await Assert
            .That(Statements(second))
            .IsEquivalentTo(
                ["external entity Seat {", "alter entity Ticket {"],
                CollectionOrdering.Matching
            );
    }

    // Its columns are those of the new key again, so a 'restore' of its own would do, were the other table not to change.
    [Test]
    public async Task A_kept_entity_comes_back_in_the_declare_that_follows_the_new_key_of_an_external_entity()
    {
        const string one = "module m; external entity Seat { code: Int @primary; hall: Int } ";

        const string two =
            "module m; external entity Seat { code: Int; hall: Int; rules { primary(hall, code) } } ";

        const string ticket = "entity Ticket { id: Int @primary; seat: Seat } ";
        const string stub = "entity Stub { id: Int @primary; seat: Seat }";

        var texts = new List<string>();

        foreach (var project in new[] { one + ticket + stub, one + ticket, two + ticket })
        {
            texts.Add(Created([.. texts], project).Replace("  todo", ""));
        }

        var back = Created([.. texts], one + ticket + stub);

        await Assert
            .That(back.Split('\n').Where(x => x.Contains("entity")).Select(x => x.TrimEnd()))
            .IsEquivalentTo(
                [
                    "external entity Seat {",
                    "  // The entity comes back with its rows, which may be out of date.",
                    "  restore entity Stub",
                    "  alter entity Ticket {",
                    "  alter entity Stub {",
                ],
                CollectionOrdering.Matching
            );

        await Assert
            .That(Created([.. texts, back.Replace("  todo", "")], one + ticket + stub))
            .DoesNotContain("entity");
    }

    // Where no 'declare' follows it, what may refer to it comes after it, as ever.
    [Test]
    public async Task An_external_entity_with_the_same_key_stays_before_every_table()
    {
        const string ticket = "entity Ticket { id: Int @primary; seat: Seat }";
        var first = Created([], "module m; external entity Seat { code: Int @primary } " + ticket);

        var second = Created(
            [first],
            "module m; external entity Seat { code: Int @primary; hall: Int } @table(\"tickets\") "
                + ticket
        );

        await Assert
            .That(second.IndexOf("external entity Seat", StringComparison.Ordinal))
            .IsBetween(0, second.IndexOf("alter @table(", StringComparison.Ordinal));
    }

    // 'adopt' would only say that the table has the policy, so it is added in a statement that makes it.
    [Test]
    public async Task The_policy_of_an_adopted_entity_is_made_and_one_of_roles_is_asked_about()
    {
        const string external =
            "module platform; @table(\"operator\") external entity Operator { id: Uuid @primary; name: String }";

        const string managed = """
            module platform
            session operator_id: Uuid
            @table("operator")
            entity Operator { id: Uuid @primary; name: String; rules { postgres::policy(id == session.operator_id); postgres::policy(true, to: "auditor", name: "auditors") } }
            """;

        var first = Created([], external);
        var second = Created([first], managed);

        await Assert
            .That(second)
            .IsEqualTo(
                """
                module platform

                create session operator_id: Uuid

                adopt @table("operator") entity Operator {
                  id: Uuid @primary
                  name: String
                }

                alter entity Operator {
                  // 'adopt' makes nothing in the table, so its policy is made here. If the table has it already, as Goodb
                  // makes it, take this block out and write the policy in the 'rules' block of the 'adopt' above.
                  // PostgreSQL joins permissive policies with OR: one that the table has widens this one. Drop it in this file
                  // too, in a statement of its own after this block: postgres::sql { DROP POLICY its_name ON its_table; }
                  add postgres::policy(id == session.operator_id)
                  // This policy gives its roles more rows than they see now; decide, then write:
                  // add postgres::policy(true, to: "auditor", name: "auditors")
                }

                """
            );

        await Assert.That(Created([first, second], managed)).Contains("alter entity Operator {");
    }

    // 095: SQLite alone has no policy to tell of, and a project of one database writes 'sql'.
    [Test]
    [Arguments("PostgreSql", true)]
    [Arguments("Sqlite", false)]
    public async Task What_is_said_of_an_adopted_policy_is_of_the_one_database(
        string database,
        bool isTold
    )
    {
        const string managed =
            "module m; session operator_id: Int; entity A { id: Int @primary; rules { postgres::policy(id == session.operator_id) } }";

        var target = Enum.Parse<TargetDatabase>(database);
        var first = CreatedFor(
            target,
            [],
            "module m; session operator_id: Int; external entity A { id: Int @primary }"
        );
        var second = CreatedFor(target, [first], managed);

        await Assert.That(second).Contains("add postgres::policy(id == session.operator_id)");
        await Assert.That(second).DoesNotContain("postgres::sql");
        await Assert.That(second.Contains("PostgreSQL joins")).IsEqualTo(isTold);
        await Assert.That(second.Contains("block: sql { DROP POLICY")).IsEqualTo(isTold);
    }

    [Test]
    public async Task An_external_entity_that_becomes_managed_is_adopted()
    {
        var first = Created([], External);

        var second = Created([first], Managed);

        await Assert.That(second).Contains("adopt entity Operator {");
        await Assert.That(second).DoesNotContain("create entity");
        await Assert.That(Created([first, second], Managed)).DoesNotContain("entity");
    }

    [Test]
    public async Task An_external_entity_that_left_is_forgotten()
    {
        var first = Created([], External + "\nentity Kept { id: Int @primary }");
        var left = Platform + "entity Kept { id: Int @primary }";

        var second = Created([first], left);

        await Assert.That(second).Contains("drop entity Operator");
        await Assert.That(second).DoesNotContain("keep entity");
        await Assert.That(Created([first, second], left)).DoesNotContain("Operator");
    }

    [Test]
    public async Task A_constraint_name_of_an_external_table_is_not_taken_from_this_project()
    {
        var schema =
            Platform
            + "external entity Operator { "
            + Id
            + " name: String @unique(name: \"by_name\"); }\nentity Kept { id: Int @primary; name: String @unique(name: \"by_name\"); }";

        var first = Created([], schema);

        await Assert.That(Created([first], schema)).DoesNotContain("entity");
    }

    // As of any other entity: only a person knows whether it is the same one.
    [Test]
    public async Task An_external_entity_with_another_name_over_the_same_table_is_asked_about()
    {
        const string table = "@table(\"operators\") external entity ";
        var renamed = Platform + table + "Worker { " + Id + " }";
        var first = Created([], Platform + table + "Operator { " + Id + " }");

        var second = Created([first], renamed);
        var answered = Platform + "rename entity Operator to Worker;";

        await Assert.That(second).Contains("rename entity Operator to Worker");
        await Assert.That(second).Contains("todo");
        await Assert.That(second).DoesNotContain("drop entity Operator");
        await Assert.That(second).DoesNotContain("entity Worker {");
        await Assert.That(Created([first, answered], renamed)).DoesNotContain("entity");
    }

    [Test]
    public async Task An_external_entity_that_leaves_with_the_reference_to_it_is_forgotten()
    {
        var first = Created(
            [],
            Platform
                + "external entity Operator { "
                + Id
                + " } entity Kept { id: Int @primary; operator: Operator?; }"
        );

        var left = Platform + "entity Kept { id: Int @primary }";

        var second = Created([first], left);

        await Assert.That(second).Contains("drop entity Operator");
        await Assert.That(Created([first, second], left)).DoesNotContain("Operator");
    }

    // 066: the call of a default is held to its function when the entity is read, so the function comes before.
    [Test]
    public async Task A_default_that_a_function_gives_is_declared_after_the_function()
    {
        var schema =
            Platform
            + "function today(): Date = \"public.today\"\n"
            + "external entity Operator { "
            + Id
            + " at: Date @default(today()); }";

        var text = Created([], schema);

        await Assert
            .That(text.IndexOf("create function today", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("external entity Operator", StringComparison.Ordinal));

        await Assert.That(text).Contains("@default(today())");
        await Assert.That(Created([text], schema)).DoesNotContain("entity");
        await Assert.That(Created([text], schema)).DoesNotContain("function");
    }

    // It runs nothing, so that what was dropped, or has no key, keeps nothing from being said of the table (049).
    [Test]
    [Arguments("keep entity Item; drop entity Person", "")]
    [Arguments("keep entity Item", "entity Person { name: String }")]
    public async Task A_kept_entity_that_is_another_projects_now_loses_no_column(
        string kept,
        string person
    )
    {
        var before = new[]
        {
            Platform
                + "create module platform; create entity Person { id: Int @primary; name: String }; "
                + "create entity Item { id: Int @primary; owner: Person? }",
            Platform + kept,
        };

        var text = Created(before, Platform + person + " external entity Item { " + Id + " }");

        await Assert.That(text).Contains("external entity Item {");
        await Assert.That(text).DoesNotContain("alter entity Item");
        await Assert.That(text).DoesNotContain("// alter entity Item");
    }

    [Test]
    [Arguments("external ")]
    [Arguments("")]
    public async Task A_column_of_an_external_entity_is_read_by_another_member(string word)
    {
        var first = Created([], Platform + "external entity Operator { " + Id + " name: String; }");

        var second = Created(
            [first],
            Platform + word + "entity Operator { " + Id + " title: String @column(\"name\"); }"
        );

        await Assert.That(second).Contains("title: String @column(\"name\")");
        await Assert.That(second).DoesNotContain("todo");
    }

    [Test]
    public async Task A_constraint_of_an_external_entity_may_have_the_name_of_a_kept_one()
    {
        var text = Created(
            [
                Platform
                    + "create module platform; create entity Item { "
                    + Id
                    + " name: String @unique(name: \"by_name\"); }",
                Platform + "keep entity Item;",
            ],
            Platform
                + "external entity Operator { "
                + Id
                + " name: String @unique(name: \"by_name\"); }"
        );

        await Assert.That(text).Contains("name: String @unique(name: \"by_name\")");
        await Assert.That(text).DoesNotContain("todo");
    }

    // The heads of the statements, without what is said in comments.
    private static IEnumerable<string> Statements(string migration) =>
        migration
            .Split('\n')
            .Select(x => x.Split("//")[0].TrimEnd())
            .Where(x => x.Contains("entity") || x.StartsWith("declare", StringComparison.Ordinal));
}
