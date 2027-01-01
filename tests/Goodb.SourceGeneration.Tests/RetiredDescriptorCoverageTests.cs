using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using GoodbDescriptor = Goodb.SourceGeneration.Diagnostics.DiagnosticDescriptor;
using GoodbDescriptors = Goodb.SourceGeneration.Diagnostics.DiagnosticDescriptors;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Proves every scenario of the retired descriptors (ORM023, ORM027, ORM513) is reported by an active Goodb diagnostic
/// rather than silently accepted or left to the C# compiler, and that those retired numbers are no longer declared.
/// </summary>
public sealed class RetiredDescriptorCoverageTests
{
    private const string Schema = """
        module app;

        record NewUser {
            id: Int;
            name: String;
        }

        entity User {
            id: Int @primary;
            name: String;
            orders: Set<Order>;
        }

        entity Order {
            id: Int @primary;
            user: User;
            total: Int;
        }
        """;

    [Test]
    public async Task Retired_numbers_are_not_declared()
    {
        var declared = typeof(GoodbDescriptors)
            .GetFields()
            .Select(x => x.GetValue(null))
            .OfType<GoodbDescriptor>()
            .Select(x => x.Id)
            .ToHashSet(StringComparer.Ordinal);

        await Assert.That(declared.Contains("ORM023")).IsFalse();
        await Assert.That(declared.Contains("ORM027")).IsFalse();
        await Assert.That(declared.Contains("ORM513")).IsFalse();
    }

    [Test]
    [Arguments("query q() { from u in User from u in Order select u }", "ORM140")]
    [Arguments("query q() { from u in User join u in Order on u.id == u.user select u }", "ORM064")]
    [Arguments(
        "query q() { from u in User join o in Order on o.user == u.id join o in Order on o.user == u.id select u }",
        "ORM064"
    )]
    [Arguments(
        "query q() { from u in User where any(from u in Order select u.id) select u }",
        "ORM064"
    )]
    [Arguments(
        "query q() { from u in User select { ids = (from u in Order select u.id) } }",
        "ORM064"
    )]
    [Arguments(
        "query q() { from u in User join o in Order on o.user == u.id where any(from o in Order select o.id) select u }",
        "ORM064"
    )]
    [Arguments(
        "query q() { from u in User let x = u.id where any(from x in Order select x.id) select u }",
        "ORM064"
    )]
    [Arguments("query q() { from u in User let u = u.id select u }", "ORM064")]
    [Arguments(
        "query q() { from u in User join o in Order on o.user == u.id let o = u.id select o }",
        "ORM064"
    )]
    [Arguments("query q() { from u in User let x = u.id let x = u.name select x }", "ORM064")]
    [Arguments("query q() { let x = 1 let x = 2 select x }", "ORM064")]
    [Arguments(
        "query q() { from u in User let o = u.id join o in Order on o.user == u.id select u }",
        "ORM064"
    )]
    [Arguments(
        "query q() { from u in User where any(from u in u.orders where u.id > 0) select u }",
        "ORM064"
    )]
    [Arguments(
        "mutation m(items: List<NewUser>) { insert User u from u in items { u.id = u.id; u.name = u.name } }",
        "ORM065"
    )]
    [Arguments(
        "mutation m(items: List<NewUser>) { insert User u from u in items { u.id = 1; u.name = \"a\" } }",
        "ORM443"
    )]
    public async Task Duplicate_alias_is_reported_by_an_active_diagnostic(
        string unit,
        string expectedId
    )
    {
        var diagnostics = Diagnostics(unit);
        var ids = diagnostics.Select(x => x.Id).ToArray();

        await Assert.That(ids).Contains(expectedId).Because(Format(diagnostics));
    }

    [Test]
    [Arguments("query q() { from u in User select u { missing } }", "ORM011")]
    [Arguments("query q() { from o in Order select o { user: { missing } } }", "ORM011")]
    [Arguments("query q() { from o in Order select o { missing: { id } } }", "ORM011")]
    [Arguments("query q() { from u in User select u { orders: missing } }", "ORM011")]
    [Arguments("query q() { from u in User select { u.missing } }", "ORM011")]
    [Arguments("query q() { from u in User select u.missing }", "ORM001")]
    [Arguments("mutation m() { delete User u where u.id == 1 returning one u.missing }", "ORM011")]
    [Arguments(
        "mutation m() { delete User u where u.id == 1 returning one { u.missing } }",
        "ORM011"
    )]
    [Arguments("query q() { from u in User order by u.name select distinct { u.id } }", "ORM144")]
    public async Task Member_not_in_shape_is_reported_by_an_active_diagnostic(
        string unit,
        string expectedId
    )
    {
        var diagnostics = Diagnostics(unit);
        var ids = diagnostics.Select(x => x.Id).ToArray();

        await Assert.That(ids).Contains(expectedId).Because(Format(diagnostics));
    }

    [Test]
    [Arguments(
        "mutation m() { insert User u { u.id = 1; u.name = \"a\" } on conflict update { u.name = \"b\" } }",
        "ORM105"
    )]
    [Arguments(
        "mutation m() { insert User u { u.id = 1; u.name = \"a\" } on conflict keep }",
        "ORM105"
    )]
    [Arguments(
        "mutation m() { insert User u { u.id = 1; u.name = \"a\" } on conflict ignore }",
        "ORM105"
    )]
    [Arguments(
        "mutation m() { insert User u { u.id = 1; u.name = \"a\" } else update { u.name = \"b\" } }",
        "ORM590"
    )]
    [Arguments(
        "mutation m() { insert User u { u.id = 1; u.name = \"a\" } else keep returning u.id }",
        "ORM590"
    )]
    public async Task Removed_on_conflict_and_targetless_else_are_reported_by_active_diagnostics(
        string unit,
        string expectedId
    )
    {
        var diagnostics = Diagnostics(unit);
        var ids = diagnostics.Select(x => x.Id).ToArray();

        await Assert.That(ids).Contains(expectedId).Because(Format(diagnostics));
    }

    private static Diagnostic[] Diagnostics(string unit)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", Schema),
            new TestAdditionalText("schema/units.goql", $"module app;\n{unit}")
        );

        var run = driver.RunGenerators(CSharpCompilation.Create("Tests")).GetRunResult();

        return run.Results.SelectMany(x => x.Diagnostics).ToArray();
    }

    private static string Format(Diagnostic[] diagnostics) =>
        diagnostics.Length == 0
            ? "<no diagnostics>"
            : string.Join(
                "\n",
                diagnostics.Select(x => $"{x.Id}: {x.GetMessage(CultureInfo.InvariantCulture)}")
            );
}
