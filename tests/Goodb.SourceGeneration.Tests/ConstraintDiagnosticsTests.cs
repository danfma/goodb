using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 012: constraint/annotation diagnostics (ORM030 type mismatch, ORM031 unknown member,
// ORM105 removed form, ORM106 unknown annotation).
public sealed class ConstraintDiagnosticsTests
{
    private static string[] DiagnosticIds(string schema)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/diag.goql", schema)
        );
        driver = driver.RunGenerators(CSharpCompilation.Create("Tests"));
        return driver
            .GetRunResult()
            .Results.SelectMany(r => r.Diagnostics)
            .Select(d => d.Id)
            .ToArray();
    }

    [Test]
    public async Task Unknown_constraint_reports_ORM106()
    {
        var ids = DiagnosticIds("module d;\nentity E { @primary id: Uuid; @bogus a: String; }");
        await Assert.That(ids).Contains("ORM106");
    }

    [Test]
    public async Task Type_incompatible_constraint_reports_ORM030()
    {
        // max_length on an int member.
        var ids = DiagnosticIds(
            "module d;\nentity E { @primary id: Uuid; @max_length(5) n: Int; }"
        );
        await Assert.That(ids).Contains("ORM030");
    }

    [Test]
    public async Task Entity_constraint_unknown_member_reports_ORM031()
    {
        var ids = DiagnosticIds(
            "module d;\n@unique(a, ghost) entity E { @primary id: Uuid; a: String; }"
        );
        await Assert.That(ids).Contains("ORM031");
    }

    [Test]
    public async Task Removed_modifier_reports_ORM105()
    {
        var ids = DiagnosticIds("module d;\nentity E { id: Uuid primary; }");
        await Assert.That(ids).Contains("ORM105");
    }

    [Test]
    public async Task Scalar_with_unknown_base_reports_ORM033()
    {
        var ids = DiagnosticIds(
            "module d;\n@min_length(1) scalar Bad extending Nope;\nentity E { @primary id: Uuid; }"
        );
        await Assert.That(ids).Contains("ORM033");
    }

    [Test]
    public async Task Inheritance_duplicate_member_reports_ORM034()
    {
        var ids = DiagnosticIds(
            "module d;\nabstract entity A { x: Int; }\nentity B extending A { @primary id: Uuid; x: Int; }"
        );
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Unknown_base_reports_ORM034()
    {
        var ids = DiagnosticIds("module d;\nentity B extending Ghost { @primary id: Uuid; }");
        await Assert.That(ids).Contains("ORM034");
    }

    [Test]
    public async Task Duplicate_as_name_reports_ORM032()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { @primary id: Uuid; @unique(name: \"dup\") a: String; @unique(name: \"dup\") b: String; }"
        );
        await Assert.That(ids).Contains("ORM032");
    }

    [Test]
    public async Task Unknown_annotation_reports_ORM106()
    {
        var ids = DiagnosticIds(
            "module d;\nentity E { @primary id: Uuid; @foo(\"x\") a: String; }"
        );
        await Assert.That(ids).Contains("ORM106");
    }
}
