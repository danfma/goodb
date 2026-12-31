using System.Linq;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Language.Tests.Replay;

/// <summary><c>external view</c> and <c>adopt view</c> in the migration language (099).</summary>
public class ExternalViewReplayTests
{
    private const string Tables = """
        create module sales
        create entity Shop { id: Int @primary; name: String }
        create entity Sale { id: Int @primary; shop: Shop; amount: Int }
        """;

    private const string OldEntity =
        "external @table(\"revenue\") entity sales.Revenue { shop: Int @primary; total: Int }";

    private const string External =
        "external @table(\"revenue\") view sales.Revenue { shop: Shop; total: Int }";

    private const string Managed =
        "create @table(\"revenue\") view sales.Revenue { from s in Sale select { s.shop; total = s.amount } }";

    [Test]
    [Arguments(External)]
    [Arguments(OldEntity + "\n" + External)]
    [Arguments(Managed + "\n" + External)]
    [Arguments(External + "\n" + External)]
    [Arguments(External + "\n" + OldEntity + "\n" + External)]
    public async Task It_takes_the_place_of_what_has_its_name(string written)
    {
        var module = Replayed.State(Tables, written).Modules.Single();
        var view = module.Entities.Single(x => x.Name == "Revenue");

        await Assert.That(view.IsExternalView).IsTrue();
        await Assert.That(module.Views.Count).IsEqualTo(0);
        await Assert.That(view.References.Single().Name).IsEqualTo("shop");
    }

    [Test]
    public async Task An_external_entity_takes_its_place_again()
    {
        var module = Replayed.State(Tables, External, OldEntity).Modules.Single();

        await Assert.That(module.Entities.Single(x => x.Name == "Revenue").IsView).IsFalse();
    }

    // 308: before there were views, one was mapped as an external entity.
    [Test]
    [Arguments(External)]
    [Arguments(OldEntity)]
    public async Task An_adopted_one_is_a_view_of_the_migrations(string before)
    {
        var module = Replayed
            .State(Tables, before, Managed.Replace("create ", "adopt "))
            .Modules.Single();

        await Assert.That(module.Views.Single().Name).IsEqualTo("Revenue");
        await Assert.That(module.Entities.Any(x => x.Name == "Revenue")).IsFalse();
    }

    [Test]
    public async Task A_view_that_is_created_over_an_external_entity_is_told_to_adopt_it()
    {
        var told = Replayed.Said(Tables, OldEntity, Managed);

        await Assert.That(told).Contains("external entity").And.Contains("'adopt view'");
    }

    [Test]
    public async Task A_dropped_one_is_forgotten()
    {
        var module = Replayed.State(Tables, External, "drop view sales.Revenue").Modules.Single();

        await Assert.That(module.Entities.Any(x => x.Name == "Revenue")).IsFalse();
    }

    [Test]
    public async Task A_view_reads_it()
    {
        var said = Replayed.Said(
            Tables,
            External,
            "create view sales.Large { from r in Revenue where r.total > 9 select { r.shop; r.total } }"
        );

        await Assert.That(said).IsEmpty();
    }

    [Test]
    [Arguments("alter entity Revenue { drop total }", "is an external view and no entity")]
    [Arguments("drop entity Revenue", "is an external view and no entity")]
    [Arguments("keep entity Revenue", "is an external view and no entity")]
    [Arguments("rename entity Revenue to Income", "is an external view and no entity")]
    [Arguments("adopt entity Revenue { total: Int }", "'adopt view' takes it with its query")]
    [Arguments("create view Revenue { from s in Sale select { s.id } }", "'adopt view' takes it")]
    [Arguments(
        "alter view Revenue { from s in Sale select { s.id } }",
        "write 'external view Revenue' whole"
    )]
    [Arguments("create entity Revenue { id: Int @primary }", "already exists")]
    [Arguments(
        "adopt view Sale { from s in Shop select { s.id } }",
        "there is no external view 'Sale'"
    )]
    [Arguments("adopt view Nothing { from s in Shop select { s.id } }", "nor an external entity")]
    [Arguments("external view Sale { id: Int }", "write 'drop entity Sale' first")]
    [Arguments(
        "insert Revenue r { r.total = 1 }",
        "an external view, which is read and never written"
    )]
    [Arguments("external view Other { id: Int @primary }", "which has no key and no rules")]
    [Arguments(
        "declare { external view Other { id: Int } } run { sql { SELECT 1 } }",
        "a statement about a view is not part of 'declare'"
    )]
    [Arguments("create entity Note { id: Int @primary; about: Revenue }", "Revenue")]
    public async Task What_does_not_fit_it_is_refused(string change, string said)
    {
        var told = Replayed.Said(Tables, External, "module sales\n" + change);

        await Assert.That(told).Contains(said);
    }

    [Test]
    public async Task One_of_the_migrations_is_adopted_by_none()
    {
        var told = Replayed.Said(Tables, Managed, Managed.Replace("create ", "adopt "));

        await Assert.That(told).Contains("is of the migrations already");
    }

    [Test]
    [Arguments("external view sales.Place { id: Int }")]
    [Arguments("adopt view sales.Place { from s in Shop select { s.id } }")]
    public async Task An_entity_that_another_one_refers_to_is_no_view(string view)
    {
        var told = Replayed.Said(
            Tables,
            "module sales\nexternal entity Place { id: Int @primary }\ncreate entity Visit { id: Int @primary; place: Place }",
            view
        );

        await Assert.That(told).Contains("Visit.place still refers to Place");
    }

    [Test]
    [Arguments("external view V")]
    [Arguments("external view V {")]
    [Arguments("external trait V { id: Int }")]
    [Arguments("adopt view V")]
    public async Task One_that_cannot_be_read_is_told_once(string written)
    {
        var file = MigrationParser.Parse("migrations/0001_a.goml", "module sales\n" + written);

        await Assert.That(file.Diagnostics).HasSingleItem();
    }
}
