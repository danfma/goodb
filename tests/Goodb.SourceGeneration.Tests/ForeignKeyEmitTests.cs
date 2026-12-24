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
    [Arguments("id: Int { constraint primary; }", "id")]
    [Arguments("code: Int; constraint primary on (code);", "code")]
    [Arguments("id: Int { constraint primary; annotation column(\"target_key\"); }", "target_key")]
    public async Task Reference_to_a_single_column_key_is_a_foreign_key(
        string members,
        string column
    )
    {
        var generated = Generate(
            $$"""
            entity Target { {{members}} }
            entity Owner { id: Int { constraint primary; } target: Target; }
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
    [Arguments("entity Target { a: Int; b: Int; constraint primary on (a, b); }")]
    [Arguments("abstract entity Target { id: Int { constraint primary; } }")]
    public async Task Reference_without_a_table_and_a_single_column_key_is_no_foreign_key(
        string target
    )
    {
        var generated = Generate(
            $$"""
            {{target}}
            entity Owner { id: Int { constraint primary; } target: Target; }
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
            entity Target { id: Int { constraint primary; } }
            entity Owner { id: Int { constraint primary; } {{reference}}: Target; }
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
