using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>A literal no <c>Float</c> or <c>Double</c> holds is refused by GoodbQL, not by the C# compiler.</summary>
public sealed class RealLiteralRangeTests
{
    // Beyond float.MaxValue (about 3.4e38) and beyond double.MaxValue (about 1.8e308).
    private static readonly string BeyondFloat = "4" + new string('0', 38) + ".0";
    private static readonly string BeyondDouble = "2" + new string('0', 308) + ".0";

    private const string Schema = """
        module app;

        entity Reading { id: Int { constraint primary; } single: Float; ratio: Double; }

        """;

    [Test]
    [Arguments("query q() { from r in Reading where r.single > # select r }", true)]
    [Arguments("query q() { from r in Reading where r.single > -# select r }", true)]
    [Arguments("query q() { from r in Reading where r.single in [1.5, #] select r }", true)]
    [Arguments("mutation q() { delete Reading r where r.single == # }", true)]
    [Arguments(
        "mutation q() { insert Reading r { r.id = 1 r.single = # r.ratio = 1 } }",
        true,
        "ORM058"
    )]
    [Arguments("query q() { from r in Reading where r.ratio < # select r }", false)]
    [Arguments("query q() { from r in Reading where r.ratio not in [-#] select r }", false)]
    [Arguments(
        "mutation q() { update Reading r where r.id == 1 set { r.ratio = # } }",
        false,
        "ORM058"
    )]
    public async Task A_literal_beyond_the_range_of_its_type_is_a_build_error(
        string unit,
        bool isFloat,
        string expected = "ORM065"
    )
    {
        var source = Schema + unit.Replace("#", isFloat ? BeyondFloat : BeyondDouble);

        await Assert.That(CompileErrors(source)).IsEmpty();
        await Assert.That(Diagnostics(source)).Contains(expected);
    }

    [Test]
    public async Task A_check_refuses_it_too()
    {
        var source =
            Schema
            + $"entity Limit {{ id: Int {{ constraint primary; }} v: Float; constraint check (v < {BeyondFloat}); }}";

        await Assert.That(Diagnostics(source)).Contains("ORM132");
    }

    [Test]
    public async Task The_largest_values_are_accepted()
    {
        var source =
            Schema
            + "query q() { from r in Reading where r.single <= 340282346638528859811704183484516925440.0 "
            + $"&& r.ratio <= 1{new string('0', 308)}.0 select r }}";

        await Assert.That(Diagnostics(source)).IsEmpty();
        await Assert.That(CompileErrors(source)).IsEmpty();
    }

    private static string[] Diagnostics(string source) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", source))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
                .Diagnostics.Select(x => x.Id),
        ];

    // The errors of the C# compiler over what was generated.
    private static string[] CompileErrors(string source) =>
        [.. GeneratedCodeCompilation.Errors(source, userCode: string.Empty).Select(x => x.Id)];
}
