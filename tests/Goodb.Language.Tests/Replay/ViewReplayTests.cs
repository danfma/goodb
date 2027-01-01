using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Language.Tests.Replay;

/// <summary>Views in the migration language (099).</summary>
public class ViewReplayTests
{
    private const string Created = """
        create module sales

        create entity Shop {
          id: Int @primary
          name: String
        }

        create entity Sale {
          id: Int @primary
          shop: Shop
          amount: Int
          status: String
        }

        create view PaidSale {
          from s in Sale
          where s.status == "paid"
          select { s.shop; s.amount }
        }
        """;

    [Test]
    public async Task A_created_view_is_in_the_schema_with_its_query()
    {
        await Assert
            .That(Views(Created))
            .IsEqualTo("\"sales\".\"paid_sale\" (shop_id, amount) reads sales.Sale");
    }

    [Test]
    public async Task A_view_takes_the_table_and_the_module_that_are_written()
    {
        var views = Views(
            Created,
            """create @table("paid", schema: "reports") view sales.Other { from s in Sale select { s.id } }"""
        );

        await Assert.That(views).Contains("\"reports\".\"paid\" (id) reads sales.Sale");
    }

    [Test]
    public async Task An_altered_view_has_the_new_query_alone()
    {
        var views = Views(Created, "alter view sales.PaidSale { from s in Sale select { s.id } }");

        await Assert.That(views).IsEqualTo("\"sales\".\"paid_sale\" (id) reads sales.Sale");
    }

    [Test]
    public async Task A_dropped_view_is_gone()
    {
        await Assert.That(Views(Created, "drop view sales.PaidSale")).IsEmpty();
    }

    [Test]
    public async Task A_member_leaves_together_with_the_view_that_names_it()
    {
        var views = Views(
            Created,
            """
            alter entity sales.Sale { drop status }
            alter view sales.PaidSale { from s in Sale select { s.amount } }
            """
        );

        await Assert.That(views).IsEqualTo("\"sales\".\"paid_sale\" (amount) reads sales.Sale");
    }

    [Test]
    public async Task A_renamed_module_takes_its_views_along()
    {
        var views = Views(Created, "rename module sales to shop");

        await Assert.That(views).Contains("\"shop\".\"paid_sale\"");
    }

    [Test]
    [Arguments("create view PaidSale { from s in Sale select { s.id } }", "already")]
    [Arguments("create view Sale { from s in Shop select { s.id } }", "already")]
    [Arguments("create entity PaidSale { id: Int @primary }", "already")]
    [Arguments("rename entity Shop to PaidSale", "already")]
    [Arguments("alter view Missing { from s in Sale select { s.id } }", "no view 'Missing'")]
    [Arguments("drop view Missing", "no view 'Missing'")]
    [Arguments("drop view Sale", "no view 'Sale'")]
    [Arguments("create view Bad { from s in Missing select { s.id } }", "Missing")]
    [Arguments("create view Bad { from s in Sale select { s.missing } }", "missing")]
    [Arguments("create view Bad { from s in Bad select { s.id } }", "reads itself")]
    [Arguments(
        """create @table("shop") view Bad { from s in Sale select { s.id } }""",
        "one name in the database"
    )]
    [Arguments("alter entity Sale { drop status }", "'alter view' or 'drop view'")]
    [Arguments("alter entity Sale { rename status to state }", "'alter view' or 'drop view'")]
    [Arguments("drop entity Sale", "'alter view' or 'drop view'")]
    [Arguments(
        "drop entity Sale\ndrop entity Shop\ndrop module sales",
        "still has the view 'PaidSale'"
    )]
    public async Task What_leaves_no_view_that_can_be_made_is_refused(string change, string said)
    {
        var told = Replayed.Said(Created, "module sales\n" + change);

        await Assert.That(told).Contains("ORM236 0002");
        await Assert.That(told).Contains(said);
    }

    [Test]
    [Arguments(
        "create session tenant: Int\nalter entity Sale { add postgres::policy(id == session.tenant) }"
    )]
    [Arguments(
        "create session tenant: Int\nalter entity Shop { add postgres::policy(id == session.tenant) }\nalter view PaidSale { from s in Sale select { s.shop; name = s.shop.name } }\nalter @materialized view Kept { from p in PaidSale select { p.name } }"
    )]
    public async Task A_policy_that_comes_under_one_that_keeps_its_rows_is_refused(string change)
    {
        const string kept =
            "module sales\ncreate @materialized view Kept { from p in PaidSale select { p.amount } rules { index(amount) } }";

        var told = Replayed.Said(Created, kept, "module sales\n" + change);

        await Assert.That(Replayed.Said(Created, kept)).IsEmpty();
        await Assert.That(told).Contains("ORM236 0003");
        await Assert.That(told).Contains("'Kept' is materialized and reads 'sales.S");
        await Assert.That(told).Contains("which has a policy");
    }

    // PostgreSQL has the indexes of a view among the names of its schema.
    [Test]
    [Arguments("index(amount, name: \"shop\")", "shop")]
    [Arguments("index(amount, name: \"kept\")", "kept")]
    [Arguments("index(amount, name: \"paid_sale\")", "paid_sale")]
    [Arguments("index(amount, name: \"free\")", "")]
    public async Task An_index_of_a_view_with_the_name_of_another_thing_is_refused(
        string rule,
        string taken
    )
    {
        var told = Replayed.Said(
            Created,
            $"module sales\ncreate @materialized view Kept {{ from p in PaidSale select {{ p.amount }} rules {{ {rule} }} }}"
        );

        if (taken.Length == 0)
        {
            await Assert.That(told).IsEmpty();

            return;
        }

        await Assert.That(told).Contains("ORM032 0002").And.Contains($"'{taken}'");
    }

    [Test]
    [Arguments("create view V")]
    [Arguments("create view V {")]
    [Arguments("create view V { from s in Sale }")]
    [Arguments("create view V(id: Int) { from s in Sale select { s.id } }")]
    [Arguments("create view { from s in Sale select { s.id } }")]
    [Arguments("drop view")]
    public async Task One_that_cannot_be_read_is_told_once(string written)
    {
        var file = MigrationParser.Parse("migrations/0001_a.goml", "module sales\n" + written);

        await Assert.That(file.Diagnostics).HasSingleItem();
        await Assert.That(file.Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM230");
    }

    [Test]
    public async Task What_follows_a_view_is_read()
    {
        var file = MigrationParser.Parse(
            "migrations/0001_a.goml",
            Created + "\ndrop view PaidSale\n"
        );

        await Assert.That(file.Diagnostics).IsEmpty();
        await Assert.That(file.Statements.Count).IsEqualTo(5);
        await Assert.That(file.Statements[4]).IsTypeOf<DropView>();
    }

    [Test]
    public async Task A_data_statement_writes_to_no_view()
    {
        var told = Replayed.Said(Created, "module sales\ndelete PaidSale p where p.amount > 1");

        await Assert.That(told).Contains("ORM239 0002");
        await Assert.That(told).Contains("'PaidSale' is a view");
    }

    [Test]
    [Arguments("from s in Sale take 10 select { s.id }")]
    [Arguments("from s in Sale select { s.id; state = lower(s.status) }")]
    public async Task What_the_build_warns_of_is_not_refused(string query)
    {
        var told = Replayed.Said(
            Created,
            $"create view sales.Warned {{ {query} }}",
            "alter entity sales.Sale { add note: String? }"
        );

        await Assert.That(told).IsEmpty();
    }

    // A file that was applied before #432 may have the first one; with the second it has the same SQL.
    [Test]
    [Arguments("o", "'o' was another row before 'group', and 'g' holds the rows of 's'")]
    [Arguments("s", "")]
    [Arguments("x", "")]
    public async Task The_rows_of_a_group_take_no_name_of_another_source(string name, string told)
    {
        var said = Replayed.Said(
            Created,
            $"create view sales.Busy {{ from s in Sale join o in Sale on o.id == s.id group s by s.shop into g select {{ g.shop; n = count(from {name} in g where {name}.amount > 1) }} }}"
        );

        if (told.Length == 0)
        {
            await Assert.That(said).IsEmpty();
        }
        else
        {
            await Assert.That(said).StartsWith("ORM236").And.Contains(told);
        }
    }

    // Each view of the last state, with its columns and the entities that it reads.
    private static string Views(params string[] migrations)
    {
        var state = Replayed.State(migrations);

        return string.Join(
            "\n",
            ReplayedViewRules
                .EntitiesOf(state, NamingConvention.SnakeCase)
                .Views.Views.Select(x =>
                    $"\"{x.Name.Schema}\".\"{x.Name.Name}\" ({string.Join(", ", x.Columns)}) reads "
                    + string.Join(", ", x.Model.View!.Reads)
                )
        );
    }
}
