using Goodb.SourceGeneration.Projects;

namespace Goodb.SourceGeneration.Names;

public sealed class ProjectReachTests
{
    private static readonly ProjectFile Alone = new("alone.goql", "module alone");

    // Every kind of what a module declares and a file of another may name.
    [Test]
    [Arguments("entity Order {\n    id: Uuid\n}", "Order")]
    [Arguments("trait Order {\n    id: Uuid\n}", "Order")]
    [Arguments("record Order {\n    id: Uuid\n}", "Order")]
    [Arguments("scalar Order extending String", "Order")]
    [Arguments("alias Order = String", "Order")]
    // A function is named with its module.
    [Arguments("function order(value: String) -> String", "shop.order")]
    public async Task What_a_name_means_is_reached(string declaration, string name)
    {
        var declaring = new ProjectFile("shop.goql", $"module shop\n\n{declaration}\n");
        var naming = new ProjectFile("desk.goql", $"module desk\n\nalias Named = {name}\n");

        await Assert
            .That(PathsReached(naming, declaring))
            .IsEquivalentTo([naming.Path, declaring.Path]);
    }

    [Test]
    public async Task What_the_module_itself_declares_reaches_no_other()
    {
        var declaring = new ProjectFile("shop.goql", "module shop\n\nalias Order = String\n");

        var naming = new ProjectFile(
            "desk.goql",
            "module desk\n\nalias Order = String\nalias Named = Order\n"
        );

        await Assert.That(PathsReached(naming, declaring)).IsEquivalentTo([naming.Path]);
    }

    // A unit looks for an entity among the entities alone.
    [Test]
    public async Task What_the_module_declares_of_another_kind_hides_nothing()
    {
        var declaring = new ProjectFile("shop.goql", "module shop\n\nentity Order { id: Uuid }\n");

        var naming = new ProjectFile(
            "desk.goql",
            "module desk\n\nscalar Order extending String\n\nquery all() { from o in Order select o }\n"
        );

        await Assert
            .That(PathsReached(naming, declaring))
            .IsEquivalentTo([naming.Path, declaring.Path]);
    }

    [Test]
    public async Task A_module_is_reached_through_another_and_not_through_a_comment()
    {
        var last = new ProjectFile("last.goql", "module last\n\nalias Text = String\n");
        var middle = new ProjectFile("middle.goql", "module middle\n\nalias Line = last.Text\n");

        var naming = new ProjectFile(
            "desk.goql",
            "module desk\n\n// As alone.goql says.\nalias Named = middle.Line\n"
        );

        await Assert
            .That(PathsReached(naming, middle, last))
            .IsEquivalentTo([naming.Path, middle.Path, last.Path]);
    }

    [Test]
    public async Task What_extends_a_type_is_reached_with_no_name()
    {
        var extending = new ProjectFile(
            "dates.goql",
            "module dates\n\nextension Date { half { this.month } }\n"
        );

        var reading = new ProjectFile("desk.goql", "module desk\n\nalias Day = Date\n");

        await Assert
            .That(PathsReached(reading, extending))
            .IsEquivalentTo([reading.Path, extending.Path]);
    }

    // Beside a file that nothing names, which is never reached.
    private static IEnumerable<string> PathsReached(
        ProjectFile naming,
        params ProjectFile[] others
    ) => new ProjectReach([Alone, naming, .. others]).Of(naming).Select(x => x.Path);
}
