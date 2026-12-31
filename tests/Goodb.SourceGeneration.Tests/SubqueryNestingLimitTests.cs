using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// What 026 lets one nest counts against the limits of nesting too: queries in parentheses, a <c>let</c> made of
/// another, and a clause after a page, each of which the generator recurses over. The generator runs on a thread with
/// a small stack, which a missing limit overflows.
/// </summary>
[NotInParallel]
public sealed class SubqueryNestingLimitTests
{
    private const int Huge = 20_000;

    // The stack a secondary thread has on Windows.
    private const int SmallStack = 1024 * 1024;

    private const string Schema =
        "module app\nentity A { id: Int @primary; all: Set<B> }\nentity B { id: Int @primary; a: A }\n";

    // '#' stands for the level, so that no name is taken twice.
    public static IEnumerable<(string Open, string Core, string Close)> Nestings() =>
        [
            ("(from b# in x.all select ", "x.id", ")"),
            ("(from b# in B where ", "true", " select b#.id)"),
            ("count(from b# in x.all where ", "true", ")"),
            ("any(from b# in x.all where ((", "true", ")))"),
        ];

    [Test]
    [MethodDataSource(nameof(Nestings))]
    public async Task A_query_nested_too_deeply_is_reported(string open, string core, string close)
    {
        var levels = Enumerable.Range(0, Huge).ToList();
        var expression =
            string.Concat(
                levels.Select(i =>
                    open.Replace("#", i.ToString(System.Globalization.CultureInfo.InvariantCulture))
                )
            )
            + core
            + string.Concat(
                Enumerable
                    .Reverse(levels)
                    .Select(i =>
                        close.Replace(
                            "#",
                            i.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        )
                    )
            );

        await AssertReported($"query q() {{ from x in A select {{ v = {expression} }} }}");
    }

    [Test]
    public async Task Parentheses_are_counted_through_the_queries_in_them()
    {
        var open = Repeated("(", 100) + "(from b in x.all where ";
        var expression = open + Repeated("(", 100) + "b.id > 0" + Repeated(")", 100);
        var query = expression + " select b.id)" + Repeated(")", 100);

        await AssertReported($"query q() {{ from x in A select {{ v = {query} }} }}");
    }

    [Test]
    public async Task A_value_made_of_another_twenty_thousand_times_is_reported() =>
        await AssertReported(
            "query q() { from x in A let v0 = x.id + 1; "
                + Chain(Huge, i => $"let v{i} = v{i - 1} + 1; ")
                + $"where v{Huge} > 0 select x }}"
        );

    [Test]
    public async Task A_value_read_twice_and_made_of_another_twenty_thousand_times_is_reported() =>
        await AssertReported(
            "query q() { from x in A let v0 = x.id + 1; "
                + Chain(Huge, i => $"let v{i} = v{i - 1} + v{i - 1}; ")
                + $"where v{Huge} > v{Huge} select x }}"
        );

    [Test]
    public async Task A_collection_named_after_another_twenty_thousand_times_is_reported() =>
        await AssertReported(
            "query q() { from x in A let c0 = x.all; "
                + Chain(Huge, i => $"let c{i} = c{i - 1}; ")
                + $"select {{ n = count(c{Huge}) }} }}"
        );

    // Each reads the one before it twice, so what is written doubles with each.
    [Test]
    public async Task A_named_query_that_reads_the_one_before_it_is_reported()
    {
        await AssertReported(
            "query q() { from x in A let c0 = (from b in x.all select b.id); "
                + Chain(
                    40,
                    i =>
                        $"let c{i} = (from b{i} in x.all where count(c{i - 1}) > 0 && any(c{i - 1}) select b{i}.id); "
                )
                + "select { n = count(c40) } }"
        );
    }

    [Test]
    public async Task A_clause_after_a_page_too_many_times_is_reported() =>
        await AssertReported(
            "query q() { from x in A order by x.id "
                + Repeated("take 1 where x.id > 0 ", Huge)
                + "select x }"
        );

    [Test]
    public async Task What_is_within_the_limits_builds()
    {
        var result = Run(
            Schema
                + "query q() { from x in A let v0 = x.id + 1; "
                + Chain(30, i => $"let v{i} = v{i - 1} + v{i - 1} - v{i - 1}; ")
                + "where v30 > 0 order by x.id "
                + Repeated("take 1 where x.id > 0 ", 8)
                + "select { x.id; n = count(from a in x.all where count(from b in x.all where any(from c in x.all where c.id > 0)) > 0) } }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // A value read once is written once, however long the chain that leads to it.
    [Test]
    public async Task A_long_value_read_once_counts_once()
    {
        var result = Run(
            Schema
                + $"query q() {{ from x in A let v0 = {Balanced(0, 8192)}; "
                + Chain(20, i => $"let v{i} = v{i - 1} && x.id > 0; ")
                + "where v20 select x }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // The name a lambda gives to the value of a query is that value, written again at each use.
    [Test]
    public async Task A_value_deep_as_its_uses_and_its_body_together_is_reported()
    {
        var sum = string.Join(" + ", Enumerable.Repeat("1", 480));
        var inner = $"sum(from d in x.all let v = d.id; select v + {sum})";

        await AssertReported(
            $"query q() {{ from x in A select {{ n = sum(from b in x.all let w = {inner}; select w + {sum}) }} }}"
        );
    }

    [Test]
    public async Task A_value_that_each_level_writes_thirty_times_is_reported()
    {
        var lets = new System.Text.StringBuilder();
        var value = "x.id";

        for (var i = 1; i <= 5; i++)
        {
            var uses = string.Join(" + ", Enumerable.Repeat($"v{i}", 30));

            lets.Append(
                System.Globalization.CultureInfo.InvariantCulture,
                $"let s{i} = (from b{i} in x.all select {value}); "
            );

            value = $"sum(from v{i} in s{i} select {uses})";
        }

        await AssertReported($"query q() {{ from x in A {lets}select {{ n = {value} }} }}");
    }

    // A value read once is written where it is read, so the alias of a layered aggregate writes all of it again.
    [Test]
    public async Task A_value_written_where_it_is_read_counts_at_each_use_of_its_name()
    {
        var lets = new System.Text.StringBuilder();
        var value = "x.id";

        for (var i = 1; i <= 5; i++)
        {
            var uses = string.Join(" + ", Enumerable.Repeat($"q{i}", 30));

            lets.Append(
                System.Globalization.CultureInfo.InvariantCulture,
                $"let s{i} = (from b{i} in x.all let u{i} = {value} + b{i}.id; select u{i}); "
            );

            value = $"sum(from q{i} in s{i} select {uses})";
        }

        await AssertReported($"query q() {{ from x in A {lets}select {{ n = {value} }} }}");
    }

    // The keys of an order are written again in every page that follows it.
    [Test]
    public async Task A_key_that_each_page_of_each_level_writes_again_is_reported()
    {
        var key = "x.id";

        for (var i = 1; i <= 5; i++)
        {
            var pages = Repeated($"take 1 where b{i}.id > 0 ", 32);
            key = $"sum(from b{i} in x.all order by {key}, b{i}.id {pages}select b{i}.id)";
        }

        await AssertReported($"query q() {{ from x in A select {{ n = {key} }} }}");
    }

    // An alias of a value written where it is read, itself read twice, would double what is written with each pair.
    [Test]
    public async Task A_value_read_twice_through_another_name_is_computed_once()
    {
        var terms = string.Join(" + ", Enumerable.Repeat("p0", 10));
        var result = Run(
            Schema
                + "query q() { from x in A let p0 = x.id + 1; "
                + Chain(
                    14,
                    i =>
                        $"let s{i} = {terms.Replace("p0", $"p{i - 1}", System.StringComparison.Ordinal)}; let p{i} = s{i}; "
                )
                + "where p14 > 0 && p14 > x.id select x }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.GeneratedTrees.Sum(x => x.Length)).IsLessThan(200_000);
    }

    // The length of a long text is computed once: written at each of its reads, the text would be written with it.
    [Test]
    public async Task The_length_of_a_long_text_read_often_is_computed_once()
    {
        var text = string.Join(" + ", Enumerable.Repeat("x.name", 200));
        var reads = string.Join(" && ", Enumerable.Range(0, 200).Select(i => $"m > {i}"));
        var result = Run(
            "module app\nentity A { id: Int @primary; name: String }\n"
                + $"query q() {{ from x in A let s = {text}; let m = length(s); where {reads} select {{ x.id }} }}"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.GeneratedTrees.Sum(x => x.Length)).IsLessThan(200_000);
    }

    // Comparisons joined as a balanced tree: many parts, few levels.
    private static string Balanced(int from, int to) =>
        to - from == 1
            ? $"x.id == {from}"
            : $"({Balanced(from, (from + to) / 2)} || {Balanced((from + to) / 2, to)})";

    private static async Task AssertReported(string query)
    {
        var result = Run(Schema + query);

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert
            .That(string.Join(";", result.Diagnostics.Take(3).Select(x => x.ToString())))
            .Contains("ORM001");
    }

    private static string Chain(int count, System.Func<int, string> link) =>
        string.Concat(Enumerable.Range(1, count).Select(link));

    private static string Repeated(string text, int count) =>
        string.Concat(Enumerable.Repeat(text, count));

    private static GeneratorDriverRunResult Run(string source)
    {
        var driver = GeneratorTestHarness.CreateDriver(
            new TestAdditionalText("schema/app.goql", source)
        );

        var compilation = CSharpCompilation.Create("Tests");
        GeneratorDriverRunResult? result = null;

        var thread = new Thread(
            () => result = driver.RunGenerators(compilation).GetRunResult(),
            SmallStack
        );

        thread.Start();
        thread.Join();

        return result!;
    }
}
