using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>session</c> is a name a unit may give a parameter or a <c>with</c> binding.</summary>
public sealed class SessionNameTests
{
    private const string Entity = """
        module shop;

        entity Widget { id: Int { constraint primary; } name: String; }
        entity Part { id: Int { constraint primary; } widget: Widget; }
        """;

    private const string Query =
        "query by_name(@session: String) { from w in Widget where w.name == @session select w }";

    private const string OptionalQuery =
        "query search(@session: optional String) { from w in Widget where w.name == @session select w }";

    private const string RequiredBesideOptional =
        "query narrow(@session: String, @id: optional Int) { from w in Widget where w.name == @session && w.id == @id select w }";

    // The group's struct has a property called 'Session', and a 'when' reads the session from a local function.
    private const string PropertyNameBesideWhen =
        "query search_within(@Session: Int, @n: optional String) { from w in Widget where w.id == @Session where w.name == @n when @n select w }";

    private const string ShapedQuery =
        "query card(@session: Int) { from p in Part where p.id == @session select p { id, widget: { name } } }";

    private const string Insert =
        "mutation add(@session: Int, @name: String) { insert Widget w { w.id = @session w.name = @name } }";

    private const string Update =
        "mutation rename(@session: Int, @name: String) { update Widget w where w.id == @session set { w.name = @name } returning w }";

    private const string Delete =
        "mutation remove(@session: Int) { delete Widget w where w.id == @session }";

    private const string Binding = """
        mutation add_both(@id: Int, @name: String) {
          with session = (insert Widget w { w.id = @id w.name = @name })
          insert Part p { p.id = @id p.widget = session }
        }
        """;

    private const string BindingBesideParameter = """
        mutation add_bound(@session: Int, @name: String) {
          with first = (insert Widget w { w.id = @session w.name = @name })
          insert Part p { p.id = @session p.widget = first }
        }
        """;

    [Test]
    [Arguments(Query)]
    [Arguments(OptionalQuery)]
    [Arguments(RequiredBesideOptional)]
    [Arguments(PropertyNameBesideWhen)]
    [Arguments(ShapedQuery)]
    [Arguments(Insert)]
    [Arguments(Update)]
    [Arguments(Delete)]
    [Arguments(Binding)]
    [Arguments(BindingBesideParameter)]
    public async Task Unit_outside_a_group_compiles(string unit)
    {
        await Assert.That(GeneratedCodeCompilation.Errors($"{Entity}\n{unit}", "")).IsEmpty();
    }

    [Test]
    [Arguments(Query)]
    [Arguments(OptionalQuery)]
    [Arguments(RequiredBesideOptional)]
    [Arguments(PropertyNameBesideWhen)]
    [Arguments(ShapedQuery)]
    [Arguments(Insert)]
    [Arguments(Update)]
    [Arguments(Delete)]
    [Arguments(Binding)]
    [Arguments(BindingBesideParameter)]
    public async Task Unit_of_a_group_compiles(string unit)
    {
        var goql = $"{Entity}\ngroup widgets {{\n{unit}\n}}";

        await Assert.That(GeneratedCodeCompilation.Errors(goql, "")).IsEmpty();
    }
}
