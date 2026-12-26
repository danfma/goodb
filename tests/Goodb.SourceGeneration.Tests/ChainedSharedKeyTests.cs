using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// Keys chained through references that share a part: each level is resolved once, however many ways lead to it.
/// </summary>
public sealed class ChainedSharedKeyTests
{
    private const int Levels = 24;

    // Far above what the build takes, and far below what resolving each level again for each way to it would.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Test]
    public async Task A_long_chain_of_shared_keys_is_built_in_time()
    {
        var result = await Run(Chain(Levels)).WaitAsync(Limit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // A key that leads back to itself at the end of a long chain: what is cut on the way is not kept, and ends all the same.
    [Test]
    public async Task A_long_chain_of_shared_keys_that_closes_on_itself_is_refused_in_time()
    {
        var schema = Chain(Levels)
            .Replace(
                "@primary(t, i) entity L0 { t: Int; i: Int; }",
                $"@primary(t, p) @unique(t, i) entity L0 {{ t: Int; p: L{Levels}; i: Int; }}",
                StringComparison.Ordinal
            );

        var result = await Run(schema).WaitAsync(Limit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsNotEmpty();
    }

    // Two references of the first key that are held through each other, which only following their shared parts finds.
    [Test]
    public async Task A_long_chain_over_references_that_hold_each_other_is_refused_in_time()
    {
        var schema = Chain(Levels)
            .Replace(
                "@primary(t, i) entity L0 { t: Int; i: Int; }",
                "@unique(p, i) entity E { i: Int @primary; p: E; }\n"
                    + "@primary(x, i) @unique(t, x, i) entity L0 { t: Int; i: Int; x: E(p: y); y: E(p: x); }",
                StringComparison.Ordinal
            );

        var result = await Run(schema).WaitAsync(Limit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM351");
    }

    private static Task<GeneratorDriverRunResult> Run(string schema) =>
        Task.Run(() =>
            GeneratorTestHarness
                .CreateDriver(new TestAdditionalText("schema/app.goql", schema))
                .RunGenerators(CSharpCompilation.Create("Tests"))
                .GetRunResult()
        );

    // The key of each level holds a reference to the level before, which shares a part; names are short so that no column name is cut.
    private static string Chain(int levels)
    {
        var schema = new StringBuilder(
            "module app;\n@primary(t, i) entity L0 { t: Int; i: Int; }\n"
        );

        for (var level = 1; level <= levels; level++)
        {
            schema.Append(
                CultureInfo.InvariantCulture,
                $"@primary(p, i) @unique(t, p, i) entity L{level} "
                    + $"{{ t: Int; p: L{level - 1}(t: t); i: Int; }}\n"
            );
        }

        return schema.ToString();
    }
}
