using System.Globalization;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>What a mutation assigns to a member has the type of the member.</summary>
public sealed class AssignedValueTests
{
    private const string Schema = """
        module app;

        scalar TicketCode extending Uuid { }

        entity Owner { id: Uuid { constraint primary; } }

        entity T {
          id: Int { constraint primary; }
          s: String?;
          c: Char?;
          b: Byte?;
          h: Short?;
          n: Int?;
          l: Long?;
          f: Float?;
          g: Double?;
          m: Decimal?;
          flag: Bool?;
          u: Uuid?;
          code: TicketCode?;
          at: DateTime?;
          wall: LocalDateTime?;
          d: Date?;
          hour: Time?;
          doc: Json?;
          owner: Owner?;
        }
        """;

    [Test]
    [Arguments("s", "1")]
    [Arguments("c", "\"ab\"")]
    [Arguments("c", "\"\"")]
    [Arguments("b", "256")]
    [Arguments("h", "32768")]
    [Arguments("n", "\"xyz\"")]
    [Arguments("n", "1.5")]
    [Arguments("n", "2147483648")]
    [Arguments("l", "9223372036854775808")]
    [Arguments("f", "\"1\"")]
    [Arguments("g", "\"abc\"")]
    [Arguments("m", "\"abc\"")]
    [Arguments("flag", "1")]
    [Arguments("u", "\"abc\"")]
    [Arguments("u", "1")]
    [Arguments("code", "\"abc\"")]
    [Arguments("at", "\"2024-01-01\"")]
    [Arguments("wall", "\"2024-01-01T00:00:00Z\"")]
    [Arguments("d", "\"nao-e-data\"")]
    [Arguments("d", "\"2024-02-30\"")]
    [Arguments("d", "20240101")]
    [Arguments("hour", "\"25:00\"")]
    [Arguments("doc", "\"{abc}\"")]
    [Arguments("doc", "1")]
    [Arguments("doc", "\"[1\u0663]\"")]
    [Arguments("doc", "\"1\u0000 and more\"")]
    [Arguments("doc", "\"[1]\u0000\"")]
    [Arguments("owner", "\"abc\"")]
    public async Task Literal_of_another_type_is_refused(string member, string literal)
    {
        var diagnostics = Diagnostics(
            $$"""mutation m() { insert T t { t.id = 1 t.{{member}} = {{literal}} } }"""
        );

        await Assert.That(diagnostics.Count).IsEqualTo(1);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Error);

        await Assert
            .That(diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"'{member}'");
    }

    // What each database would store differently, or not at all, if it were bound as written.
    [Test]
    [Arguments("n", "1.5")]
    [Arguments("l", "9223372036854775808")]
    [Arguments("c", "\"ab\"")]
    [Arguments("c", "\"\U0001F600\"")]
    [Arguments("c", "\"\"")]
    [Arguments("flag", "\"true\"")]
    [Arguments("b", "300")]
    [Arguments("h", "40000")]
    [Arguments("n", "2147483648")]
    [Arguments("s", "1")]
    [Arguments("u", "\"nope\"")]
    [Arguments("d", "\"2024-13-45\"")]
    [Arguments("hour", "\"99:99\"")]
    [Arguments("doc", "\"not json\"")]
    public async Task Literal_of_another_type_is_refused_in_an_update(string member, string literal)
    {
        var diagnostics = Diagnostics(
            $$"""mutation m(@k: Int) { update T t where t.id == @k set { t.{{member}} = {{literal}} } }"""
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("n", "Double")]
    [Arguments("n", "String")]
    [Arguments("flag", "String")]
    [Arguments("u", "String")]
    [Arguments("d", "String")]
    [Arguments("hour", "String")]
    [Arguments("doc", "String")]
    [Arguments("c", "String")]
    [Arguments("b", "Int")]
    [Arguments("h", "Int")]
    [Arguments("n", "Long")]
    public async Task Parameter_of_another_type_is_refused_in_an_insert(string member, string type)
    {
        var diagnostics = Diagnostics(
            $$"""mutation m(@p: {{type}}) { insert T t { t.id = 1 t.{{member}} = @p } }"""
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("n", "String")]
    [Arguments("n", "Long")]
    [Arguments("g", "Int")]
    [Arguments("m", "Int")]
    [Arguments("s", "Uuid")]
    [Arguments("u", "String")]
    [Arguments("d", "DateTime")]
    [Arguments("doc", "String")]
    [Arguments("owner", "Int")]
    public async Task Parameter_of_another_type_is_refused(string member, string type)
    {
        var diagnostics = Diagnostics(
            $$"""mutation m(@id: Int, @p: {{type}}) { update T t where t.id == @id set { t.{{member}} = @p } }"""
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("d")]
    [Arguments("hour")]
    [Arguments("n")]
    [Arguments("u")]
    [Arguments("owner")]
    public async Task Now_assigned_to_a_member_that_is_not_an_instant_is_refused(string member)
    {
        var diagnostics = Diagnostics(
            $$"""mutation m(@id: Int) { update T t where t.id == @id set { t.{{member}} = std::now() } }"""
        );

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM058"]);
    }

    [Test]
    [Arguments("at")]
    [Arguments("s")]
    public async Task Now_assigned_to_an_instant_or_a_text_is_accepted(string member)
    {
        var diagnostics = Diagnostics(
            $$"""mutation m(@id: Int) { update T t where t.id == @id set { t.{{member}} = std::now() } }"""
        );

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Values_of_the_type_compile()
    {
        const string unit = """
            mutation m(@id: Int, @owner: Uuid, @code: Uuid, @l: Int, @g: Float, @h: Byte) {
              update T t where t.id == @id set {
                t.owner = @owner
                t.code = @code
                t.l = @l
                t.g = @g
                t.h = @h
                t.s = "first
            second \\ 'third'"
              }
            }
            """;

        var errors = GeneratedCodeCompilation.Errors($"{Schema}\n{unit}", string.Empty);

        await Assert.That(Diagnostics(unit)).IsEmpty();
        await Assert
            .That(errors.Where(x => x.Location.GetLineSpan().Path.Contains("commands")))
            .IsEmpty();
    }

    [Test]
    [Arguments("u: Uuid { constraint one_of(\"abc\"); }")]
    [Arguments("u: Uuid { constraint check (u != \"abc\"); }")]
    public async Task Constraint_literal_that_is_not_a_uuid_is_refused(string member)
    {
        var diagnostics = Diagnostics($"entity K {{ id: Int {{ constraint primary; }} {member} }}");

        await Assert.That(diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM058"]);
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string unit) =>
        [
            .. GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", $"{Schema}\n{unit}"))
                .RunGenerators(
                    Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Test"),
                    CancellationToken.None
                )
                .GetRunResult()
                .Diagnostics,
        ];
}
