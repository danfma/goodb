using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Two declarations that would be one entity or one table are a build error.</summary>
public sealed class DeclarationClashTests
{
    private const string First = """
        module app;

        entity A { id: Int { constraint primary; } n: Int; }
        """;

    private const string Second = """
        module app;

        entity A { id: Int { constraint primary; } other: String; }
        query q() { from a in A select a }
        """;

    [Test]
    [Arguments("schema/one.goql", "schema/two.goql")]
    [Arguments("schema/one.goql", "other/two.goql")]
    public async Task Entity_declared_twice_in_a_module_reports_both_files(string one, string two)
    {
        var result = Run(new(one, First), new(two, Second));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM013");

        var message = result
            .Diagnostics.Single(x => x.Id == "ORM013")
            .GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains(one);
        await Assert.That(message).Contains(two);
        await Assert.That(message).Contains("'A'");
    }

    [Test]
    public async Task Entity_declared_twice_in_a_file_is_reported()
    {
        var result = Run(
            new TestAdditionalText(
                "schema/one.goql",
                $"{First}\nentity A {{ id: Int {{ constraint primary; }} }}"
            )
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);
    }

    [Test]
    public async Task Abstract_base_repeated_by_each_file_that_extends_it_is_not_a_clash()
    {
        const string one = """
            module app;
            abstract entity Stamped { at: Int; }
            entity A extending Stamped { id: Int { constraint primary; } }
            """;

        const string two = """
            module app;
            abstract entity Stamped { at: Int; }
            entity B extending Stamped { id: Int { constraint primary; } }
            """;

        var result = Run(new("schema/one.goql", one), new("schema/two.goql", two));

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("module a_b; entity C", "module other; entity Other db(\"a_b.c\")")]
    [Arguments("module app; entity A db(\"users\")", "module web; entity B db(\"Users\")")]
    [Arguments("module app; entity User", "module App; entity user")]
    public async Task Entities_of_one_table_name_on_SQLite_are_reported(string one, string two)
    {
        const string body = " { id: Int { constraint primary; } }";

        var result = Run(new("schema/one.goql", one + body), new("other/two.goql", two + body));

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);

        var message = result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("schema/one.goql");
        await Assert.That(message).Contains("other/two.goql");
        await Assert.That(message).Contains("on SQLite");
    }

    [Test]
    [Arguments("module a_b; entity C", "module a; entity B_C")]
    [Arguments("module a_b; entity C", "module a; entity Other db(\"b_c\")")]
    [Arguments("module app; entity User", "module web; entity Other db(\"user\")")]
    [Arguments("module app; entity A db(\"é\")", "module app; entity B db(\"É\")")]
    public async Task Entities_of_two_table_names_on_SQLite_are_accepted(string one, string two)
    {
        const string body = " { id: Int { constraint primary; } }";

        var result = Run(new("schema/one.goql", one + body), new("other/two.goql", two + body));

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // The schema of the module keeps the two apart on SQLite, where db("…") is the whole name, and not on PostgreSQL.
    [Test]
    public async Task A_name_from_db_that_PostgreSQL_has_already_is_reported()
    {
        const string body = " { id: Int { constraint primary; } }";

        var result = Run(
            new("schema/one.goql", "module app; entity A db(\"users\")" + body),
            new("other/two.goql", "module app; entity Users" + body)
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'app.users' on PostgreSQL");
    }

    private static GeneratorDriverRunResult Run(params TestAdditionalText[] files) =>
        GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
