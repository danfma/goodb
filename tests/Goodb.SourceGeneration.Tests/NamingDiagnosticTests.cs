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
}
