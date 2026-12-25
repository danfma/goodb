using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// US9 (T112): when the active convention collapses two distinct members to the same database column
// name, the build reports a source-located ORM013 collision diagnostic rather than ambiguous SQL (FR-057).
public sealed class NamingDiagnosticTests
{
    [Test]
    public async Task Snake_case_collision_reports_ORM013()
    {
        // `userId` resolves to `user_id` under snake_case, which is the column `owner` asks for.
        const string schema = """
            module shop;

            entity Thing {
              id: Uuid { constraint primary; }
              userId: Int;
              owner: Int { annotation column("user_id"); }
            }
            """;

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/shop.goql", schema)
        );
        var result = driver.RunGenerators(CSharpCompilation.Create("Tests")).GetRunResult();

        await Assert.That(result.Diagnostics.Any(d => d.Id == "ORM013")).IsTrue();
    }

    [Test]
    public async Task Distinct_names_do_not_collide()
    {
        const string schema = """
            module shop;

            entity Thing {
              id: Uuid { constraint primary; }
              userId: Int;
              tenantId: Int;
            }
            """;

        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/shop.goql", schema)
        );
        var result = driver.RunGenerators(CSharpCompilation.Create("Tests")).GetRunResult();

        await Assert.That(result.Diagnostics.Any(d => d.Id == "ORM013")).IsFalse();
    }

    [Test]
    [Arguments("  userId: Int;\n  owner: Int { annotation column(\"user_id\"); }")]
    [Arguments("  owner: Int { annotation column(\"user_id\"); }\n  userId: Int;")]
    [Arguments("  user_key: Other;\n  owner: Int { annotation column(\"user_key_id\"); }")]
    [Arguments("  owner: Int { annotation column(\"user_key_id\"); }\n  user_key: Other;")]
    public async Task A_column_collision_is_reported_at_the_second_member(string members)
    {
        var schema =
            "module shop;\nentity Other { id: Int { constraint primary; } }\n"
            + "entity Thing {\n  id: Uuid { constraint primary; }\n"
            + members
            + "\n}\n";

        var result = GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/shop.goql", schema))
            .RunGenerators(CSharpCompilation.Create("Tests"))
            .GetRunResult();

        var span = result.Diagnostics.Single(x => x.Id == "ORM013").Location.GetLineSpan();

        await Assert.That(span.Path).IsEqualTo("schema/shop.goql");
        await Assert.That(span.StartLinePosition.Line).IsEqualTo(5);
        await Assert.That(span.StartLinePosition.Character).IsEqualTo(2);
    }
}
