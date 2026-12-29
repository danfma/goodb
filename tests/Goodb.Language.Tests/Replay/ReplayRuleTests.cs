using System.Linq;
using System.Threading.Tasks;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Language.Tests.Replay;

// The rules of a schema at the end of a migration, ORM237, and what the statements make of the replayed schema.
public sealed class ReplayRuleTests
{
    private const string Module = "create module shop;\n";

    [Test]
    public async Task Refuses_a_todo_statement_and_a_todo_value_and_goes_on()
    {
        var said = Replayed.Said(
            Module + "create entity Item { id: Int @primary; }",
            "todo;\nalter entity Item { add b: Int = todo; }\ndeclare { alter entity Item { add c: Int = todo; } } run { todo; }",
            "alter entity Item { drop b; drop c; }"
        );

        await Assert
            .That(said)
            .IsEqualTo(
                """
                ORM237 0002(1,1): Write what this has to do, in place of 'todo'.
                ORM237 0002(2,34): Write what this has to do, in place of 'todo'.
                ORM237 0002(3,44): Write what this has to do, in place of 'todo'.
                ORM237 0002(3,60): Write what this has to do, in place of 'todo'.
                """
            );
    }

    [Test]
    public async Task A_reference_may_point_to_an_entity_created_later_in_the_migration()
    {
        var state = Replayed.State(
            Module
                + "create entity Team { id: Int @primary; lead: User?; }\ncreate entity User { id: Long @primary; team: Team; }"
        );

        await Assert.That(Replayed.Sql(state)).Contains("\"lead_id\" bigint");
    }

    [Test]
    public async Task Keeps_the_errors_of_a_schema_under_their_numbers()
    {
        var composite = Replayed.Said(
            Module
                + "create entity Item { a: Int; b: Int; rules { primary(a, b); } }\ncreate entity B { id: Int @primary; owner: Item @column(\"x\"); }"
        );

        await Assert.That(composite).StartsWith("ORM341 0001(3,1): ");

        var keyless = Replayed.Said(
            Module
                + "create entity Item { name: String; }\ncreate entity B { id: Int @primary; owner: Item; }"
        );

        await Assert.That(keyless).StartsWith("ORM166 0001(3,1): ");
    }

    [Test]
    public async Task Says_an_error_at_the_last_statement_that_touched_the_entity()
    {
        var said = Replayed.Said(
            Module + "create entity Item { id: Int @primary; name: String; }",
            "alter entity Item {\n  add unique(missing);\n}"
        );

        await Assert.That(said).StartsWith("ORM031 0002(2,3): ");
    }

    [Test]
    public async Task Refuses_two_constraints_of_one_name_that_say_different_things()
    {
        var said = Replayed.Said(
            Module
                + "create entity Item { id: Int @primary; a: Int; b: Int; rules { check(a > b); } }",
            "alter entity Item { add check(a < b); }"
        );

        await Assert.That(said).StartsWith("ORM032 0002(1,21): ");
    }

    [Test]
    public async Task Folds_two_constraints_of_one_name_that_say_the_same()
    {
        var state = Replayed.State(
            Module
                + "create entity Item { id: Int @primary; a: Int; b: Int; rules { check(a > b); } }",
            "alter entity Item { add check(a > b); }"
        );

        await Assert.That(state.Modules.Single().Entities.Single().Constraints.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Refuses_a_new_constraint_under_the_name_of_a_kept_unique()
    {
        var said = Replayed.Said(
            Module + "create entity Item { id: Int @primary; code: Int @unique; other: Int; }",
            "alter entity Item { keep code; }",
            "alter @table(\"item\") entity Item { add check(other > 0, name: \"item_code_key\"); }"
        );

        await Assert.That(said).StartsWith("ORM032 0003(1,36): ");
    }

    [Test]
    public async Task Refuses_a_constraint_under_the_name_of_one_of_a_kept_table()
    {
        var said = Replayed.Said(
            Module
                + "create entity Item { id: Int @primary; a: Int @check(a > 0, name: \"positive\"); }",
            "keep entity Item;",
            "create entity Other { id: Int @primary; code: Int @unique(name: \"item_pkey\"); }"
        );

        await Assert.That(said).StartsWith("ORM032 0003(1,1): ");
    }

    [Test]
    public async Task Refuses_two_entities_over_one_table()
    {
        var said = Replayed.Said(
            Module
                + "create entity Item { id: Int @primary; }\ncreate @table(\"item\") entity B { id: Int @primary; }"
        );

        await Assert.That(said).StartsWith("ORM013 0001(3,1): ");
    }

    [Test]
    public async Task Refuses_two_members_over_one_column()
    {
        var said = Replayed.Said(
            Module + "create entity Item { id: Int @primary; a: Int; b: Int; }",
            "alter entity Item { alter b: Int @column(\"a\"); }"
        );

        await Assert.That(said).StartsWith("ORM013 0002(1,21): ");
    }

    [Test]
    public async Task Lets_two_members_exchange_their_columns()
    {
        var state = Replayed.State(
            Module + "create entity Item { id: Int @primary; a: Int; b: String; }",
            "alter entity Item { alter a: Int @column(\"b\"); alter b: String @column(\"a\"); }"
        );

        await Assert.That(Replayed.Sql(state)).Contains("\"b\" integer");
    }

    [Test]
    public async Task Refuses_a_value_for_existing_rows_that_is_not_of_the_type()
    {
        var value = Replayed.Said(
            Module + "create entity Item { id: Int @primary; }",
            "alter entity Item { add b: Int = \"x\"; }"
        );

        await Assert.That(value).Contains("0002(1,34): ");

        var now = Replayed.Said(
            Module + "create entity Item { id: Int @primary; }",
            "alter entity Item { add b: Int = std::now(); }"
        );

        await Assert.That(now).Contains("std::now()");

        var reference = Replayed.Said(
            Module
                + "create entity Item { id: Int @primary; }\ncreate entity B { id: Int @primary; }",
            "alter entity B { add owner: Item = \"x\"; }"
        );

        await Assert.That(reference).Contains("0002(1,36): ");
    }

    [Test]
    public async Task Gives_each_entity_the_database_schema_of_its_own_table_alone()
    {
        var state = Replayed.State(
            "create module shop @schema(\"public\");\ncreate entity Item { id: Int @primary; }\n"
                + "create @table(schema: \"audit\") entity B { id: Int @primary; owner: Item; }"
        );

        var module = state.Modules.Single();

        await Assert.That(module.ModuleSchema).IsEqualTo("public");
        await Assert.That(module.Entities[0].SchemaOverride).IsNull();
        await Assert.That(module.Entities[1].SchemaOverride).IsEqualTo("audit");

        var removed = Replayed.State(
            "create module shop @schema(\"public\");\ncreate entity Item { id: Int @primary; }",
            "alter module shop { remove @schema; }"
        );

        await Assert.That(Replayed.Sql(removed)).Contains("\"shop\".\"item\"");
    }

    [Test]
    public async Task Renames_a_member_in_every_constraint_that_names_it()
    {
        var state = Replayed.State(
            Module
                + "create entity Item { id: Int @primary; a: Int @check(a > 0); b: Int; rules { unique(a, b); check(a < b); } }",
            "alter entity Item { rename a to total; }"
        );

        var sql = Replayed.Sql(state);

        await Assert.That(sql).Contains("\"total\" < \"b\"");
        await Assert.That(sql).Contains("\"total\" > 0");
        await Assert.That(sql).Contains("UNIQUE (\"total\", \"b\")");
        await Assert.That(sql).DoesNotContain("\"a\" ");
    }

    [Test]
    public async Task Removes_constraints_by_members_and_by_name()
    {
        var state = Replayed.State(
            Module
                + "create entity Item { id: Int @primary; a: Int @unique @unique(name: \"one\"); b: Int @min(0); rules { unique(a, b); check(a < b); } }",
            "alter entity Item { remove unique(a, b); remove unique(a, name: \"one\"); remove unique(a); "
                + "remove check(name: \"item_check\"); remove constraint \"item_b_min\"; remove constraint \"never\"; }"
        );

        var sql = Replayed.Sql(state);

        await Assert.That(sql).DoesNotContain("UNIQUE");
        await Assert.That(sql).DoesNotContain("CHECK");
    }

    [Test]
    public async Task Asks_which_of_two_uniques_over_one_member_is_meant()
    {
        var said = Replayed.Said(
            Module
                + "create entity Item { id: Int @primary; a: Int @unique @unique(name: \"one\"); }",
            "alter entity Item { remove unique(a); }"
        );

        await Assert.That(said).StartsWith("ORM236 0002(1,21): Item has two '@unique(a)'");
    }

    [Test]
    public async Task Restates_a_member_with_the_unique_and_the_key_over_it_alone()
    {
        var state = Replayed.State(
            Module + "create entity Item { id: Int @primary; a: Int @unique; }",
            "alter entity Item { alter a: Int; }\ndeclare { alter entity Item { alter id: Long @primary; } } run { }"
        );

        var entity = state.Modules.Single().Entities.Single();

        await Assert.That(entity.Constraints).IsEmpty();
        await Assert.That(entity.Properties.First(x => x.Name == "id").DslType).IsEqualTo("Long");
    }

    [Test]
    public async Task Gives_a_step_for_each_statement_with_its_names_in_full()
    {
        var result = Replayed.Run(
            Module + "create entity Item { id: Int @primary; }",
            "module shop;\nrename entity Item to B;\nsql { SELECT 1 }\ndeclare { alter entity B { alter id: Long @primary; } } run { }"
        );

        await Assert
            .That(string.Join(",", result.Steps.Select(x => x.Statement.GetType().Name)))
            .IsEqualTo("CreateModule,CreateEntity,RenameEntity,SqlBlock,Declare");

        var renamed = (Goodb.SourceGeneration.Parsing.Migrations.RenameEntity)
            result.Steps[2].Statement;

        await Assert.That(renamed.From.Module).IsEqualTo("shop");
        await Assert.That(renamed.To.Module).IsEqualTo("shop");

        await Assert
            .That(result.Steps[2].Before.Modules.Single().Entities.Single().Name)
            .IsEqualTo("Item");

        await Assert
            .That(result.Steps[2].After.Modules.Single().Entities.Single().Name)
            .IsEqualTo("B");
    }

    [Test]
    public async Task Gives_a_step_for_each_change_of_an_alter_entity_with_the_states_around_it()
    {
        var result = Replayed.Run(
            Module + "create entity Item { id: Int @primary; a: Int; b: Int; }",
            "alter @table(\"things\") entity Item { rename a to c; alter c: Long; keep b; }\nalter entity Item;"
        );

        var steps = result.Steps.Skip(2).ToList();

        await Assert
            .That(string.Join(",", steps.Select(x => x.GetType().Name)))
            .IsEqualTo("TableStep,MemberStep,MemberStep,MemberStep");

        await Assert
            .That(string.Join(",", steps.OfType<MemberStep>().Select(x => x.Change.GetType().Name)))
            .IsEqualTo("RenameMember,AlterMember,KeepMember");

        await Assert
            .That(string.Join(" | ", steps.Select(x => $"{Told(x.Before)} > {Told(x.After)}")))
            .IsEqualTo(
                "item id:Int a:Int b:Int > things id:Int a:Int b:Int"
                    + " | things id:Int a:Int b:Int > things id:Int c:Int b:Int"
                    + " | things id:Int c:Int b:Int > things id:Int c:Long b:Int"
                    + " | things id:Int c:Long b:Int > things id:Int c:Long"
            );
    }

    [Test]
    public async Task Gives_a_declare_one_step_and_none_to_a_refused_alter()
    {
        var declared = Replayed.Run(
            Module + "create entity Item { id: Int @primary; }",
            "declare { alter entity Item { add a: Int; add b: Int; } } run { }"
        );

        await Assert
            .That(string.Join(",", declared.Steps.Skip(2).Select(x => x.GetType().Name)))
            .IsEqualTo("StatementStep");

        var refused = Replayed.Run(
            Module + "create entity Item { id: Int @primary; }",
            "alter entity Item { add a: Int; drop nothing; }"
        );

        await Assert.That(refused.Steps.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Does_not_replay_a_set_that_holds_a_file_that_is_not_valid()
    {
        var result = Replayed.Run(Module + "create entity Item { id: Int @primary; }", "nonsense;");

        await Assert.That(Replayed.Said(result)).StartsWith("ORM230 0002(1,1): ");
        await Assert.That(result.Steps).IsEmpty();
        await Assert.That(result.Final.Modules).IsEmpty();
    }

    private static string Told(SchemaState state)
    {
        var entity = state.Modules.Single().Entities.Single();

        return string.Join(
            " ",
            entity
                .Properties.Select(x => $"{x.Name}:{x.DslType}")
                .Prepend(entity.NameOverride ?? "item")
        );
    }
}
