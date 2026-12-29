using System.Globalization;
using System.Linq;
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
        // Each key has a column that it does not name, which is only a warning.
        await Assert.That(result.Diagnostics.Where(x => x.Id != "ORM345")).IsEmpty();
    }

    // A key that leads back to itself at the end of a long chain: what is cut on the way is not kept, and ends all the same.
    [Test]
    public async Task A_long_chain_of_shared_keys_that_closes_on_itself_is_refused_in_time()
    {
        var schema = Chain(Levels)
            .Replace(
                "entity L0 { t: Int; i: Int; rules { primary(t, i); } }",
                $"entity L0 {{ t: Int; p: L{Levels}; i: Int; rules {{ primary(t, p); unique(t, i); }} }}",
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
                "entity L0 { t: Int; i: Int; rules { primary(t, i); } }",
                "entity E { i: Int @primary; p: E; rules { unique(p, i); } }\n"
                    + "entity L0 { t: Int; i: Int; x: E by (p shared with y, i); y: E by (p shared with x, i); rules { primary(x, i); unique(t, x, i); } }",
                StringComparison.Ordinal
            );

        var result = await Run(schema).WaitAsync(Limit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM351");
    }

    // Following the shared part of 'r' comes back to the key of A, which is still being resolved.
    [Test]
    public async Task A_key_reached_again_through_the_reference_that_it_holds_is_refused()
    {
        var result = await Run(
                """
                module app;
                entity A { x: Int; m: A; r: B by (p shared with m, id); rules { primary(r, x); } }
                entity B { id: Int @primary; p: A; rules { unique(p, id); } }
                """
            )
            .WaitAsync(Limit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM340");
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM351");
    }

    // Each reference shares its part through the next one, around a circle of them.
    [Test]
    public async Task A_long_circle_of_references_is_refused_in_time()
    {
        var members = string.Join(
            " ",
            Enumerable
                .Range(0, Levels)
                .Select(x => $"r{x}: E(r{(x + 1) % Levels}: r{(x + 2) % Levels});")
        );

        var result = await Run($"module app;\nentity E {{ id: Int @primary; {members} }}\n")
            .WaitAsync(Limit);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsNotEmpty();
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
            "module app;\nentity L0 { t: Int; i: Int; rules { primary(t, i); } }\n"
        );

        for (var level = 1; level <= levels; level++)
        {
            var prevKey = level == 1 ? "t shared, i" : "t shared, p, i";

            schema.Append(
                CultureInfo.InvariantCulture,
                $"entity L{level} "
                    + $"{{ t: Int; p: L{level - 1} by ({prevKey}); i: Int; rules {{ primary(p, i); unique(t, p, i); }} }}\n"
            );
        }

        return schema.ToString();
    }
}
