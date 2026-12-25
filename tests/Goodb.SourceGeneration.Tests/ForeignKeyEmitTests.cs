using System.Text;
using System.Text.RegularExpressions;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Which references become foreign keys, and under which name (024).</summary>
public sealed class ForeignKeyEmitTests
{
    [Test]
    [Arguments("entity Target { @primary id: Int; }", "id")]
    [Arguments("@primary(code) entity Target { code: Int; }", "code")]
    [Arguments("entity Target { @primary @column(\"target_key\") id: Int; }", "target_key")]
    public async Task Reference_to_a_single_column_key_is_a_foreign_key(
        string target,
        string column
    )
    {
        var generated = Generate(
            $$"""
            {{target}}
            entity Owner { @primary id: Int; target: Target; }
            """
        );

        await Assert
            .That(generated)
            .Contains(
                "CONSTRAINT \"owner_target_id_fkey\" FOREIGN KEY (\"target_id\") "
                    + $"REFERENCES \"app\".\"target\" (\"{column}\")"
            );
    }

    [Test]
    [Arguments("entity Target { name: String; }")]
    [Arguments("@primary(a, b) entity Target { a: Int; b: Int; }")]
    [Arguments("abstract entity Target { @primary id: Int; }")]
    public async Task Reference_without_a_table_and_a_single_column_key_is_no_foreign_key(
        string target
    )
    {
        var generated = Generate(
            $$"""
            {{target}}
            entity Owner { @primary id: Int; target: Target; }
            """
        );

        await Assert.That(generated).DoesNotContain("FOREIGN KEY");
    }

    // The limit is in bytes, and these letters take two each.
    [Test]
    public async Task A_name_of_long_letters_is_shortened_to_63_bytes()
    {
        var reference = new string('é', 30);

        var generated = Generate(
            $$"""
            entity Target { @primary id: Int; }
            entity Owner { @primary id: Int; {{reference}}: Target; }
            """
        );

        var name = Regex.Match(generated, "CONSTRAINT \"(owner_[^\"]*_fkey)\"").Groups[1].Value;
        await Assert.That(name).IsNotEmpty();
        await Assert.That(Encoding.UTF8.GetByteCount(name)).IsLessThanOrEqualTo(63);
    }

    private static string Generate(string source)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("app.goql", "module app;\n" + source)
        );

        var result = driver
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("foreign_keys"))
            .GetRunResult();

        return string.Concat(result.GeneratedTrees.Select(x => x.ToString()));
    }
}
