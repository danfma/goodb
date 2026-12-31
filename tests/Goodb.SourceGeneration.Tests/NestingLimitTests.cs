using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>
/// The generator recurses over what is nested, and a stack overflow takes the compiler down, so what an expression,
/// a shape and a member path nest is limited. The generator runs here on a thread with a small stack, which a missing
/// limit overflows. The inputs are large, so these run one at a time.
/// </summary>
[NotInParallel]
public sealed class NestingLimitTests
{
    private const int Huge = 100_000;

#if DEBUG
    // A Debug build of the renderer takes a few times the stack for each link of a chain: on the stack below it overflows
    // at some 400 links, fewer than the parser takes. What is shipped is built in Release, which is held to that stack.
    private const int SmallStack = 2 * 1024 * 1024;
#else
    // The stack a secondary thread has on Windows.
    private const int SmallStack = 1024 * 1024;
#endif

    private const string Schema =
        "module app\nentity A { id: Int @primary; next: A?; s: String }\n";

    /// <summary>Each form of nesting, by what opens it, what is inside it and what closes it.</summary>
    public static IEnumerable<(string Open, string Core, string Close)> Nestings() =>
        [
            ("(", "x.id == 1", ")"),
            ("!(", "x.id == 1", ")"),
            ("-", "x.id > 0", ""),
            ("- (", "1", ")"),
            ("x.id > 0 ? true : ", "true", ""),
            ("x.s ?? ", "x.s", ""),
            ("x.s.Contains(", "x.s", ")"),
            ("x.s[", "x.s", "]"),
        ];

    public static IEnumerable<(string Link, string Term)> Chains() =>
        [
            (" && ", "x.id == 1"),
            (" || ", "x.id == 1"),
            (" + ", "x.id"),
            (" * ", "x.id"),
            (".Trim()", ""),
            ("[x.s]", ""),
        ];

    /// <summary>Every place where a unit reads an expression, with a hole for it.</summary>
    public static IEnumerable<string> Places() =>
        [
            "query q() { from x in A where # select x }",
            "query q() { from x in A select { v = # } }",
            "query q() { from x in A order by # select x }",
            "mutation m() { update A x where x.id == 1 set { x.id = # } }",
            "mutation m() { insert A x { x.id = 1; x.s = # } }",
        ];

    [Test]
    [MethodDataSource(nameof(Nestings))]
    public async Task A_condition_nested_a_hundred_thousand_deep_is_reported(
        string open,
        string core,
        string close
    )
    {
        var expression = Repeated(open, Huge) + core + Repeated(close, Huge);

        var result = Run($"{Schema}query q() {{ from x in A where {expression} select x }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
        await Assert
            .That(result.Diagnostics[0].Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(2);
    }

    [Test]
    [MethodDataSource(nameof(Places))]
    public async Task An_expression_nested_too_deeply_is_reported_wherever_it_is_read(string place)
    {
        var expression = Repeated("(", Huge) + "1" + Repeated(")", Huge);

        var result = Run(Schema + place.Replace("#", expression));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
    }

    [Test]
    [Arguments("entity B {\n  id: Int @primary;\n  n: Int;\n  rules {\n    check(#);\n  }\n}")]
    [Arguments("entity B {\n  id: Int @primary;\n  n: Int @check(#);\n}")]
    [Arguments("scalar C extending Int @check(#);")]
    public async Task A_check_nested_too_deeply_is_reported(string declaration)
    {
        var expression = Repeated("(", Huge) + "id > 0" + Repeated(")", Huge);

        var result = Run("module app\n" + declaration.Replace("#", expression));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
    }

    [Test]
    [MethodDataSource(nameof(Chains))]
    public async Task A_chain_a_hundred_thousand_long_is_reported(string link, string term)
    {
        var first = term.Length == 0 ? "x.s" : term;
        var expression = first + Repeated(link + term, Huge);
        var condition = link is " && " or " || " ? expression : expression + " != x.s";

        var result = Run($"{Schema}query q() {{ from x in A where {condition} select x }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
    }

    [Test]
    [Arguments(" && ", "x.id == 1", "")]
    [Arguments(" || ", "x.id == 1", "")]
    [Arguments(" + ", "x.id", " > 0")]
    public async Task A_chain_of_five_hundred_terms_builds(string link, string term, string test)
    {
        var expression = string.Join(link, Enumerable.Repeat(term, 500)) + test;

        var result = Run($"{Schema}query q() {{ from x in A where {expression} select x }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // The longest that the parser takes: what builds it has to fit in the stack, in every configuration.
    [Test]
    [Arguments(" && ", "x.id == 1", "")]
    [Arguments(" || ", "x.id == 1", "")]
    [Arguments(" + ", "x.id", " > 0")]
    public async Task The_longest_chain_that_is_taken_builds(string link, string term, string test)
    {
        var expression = string.Join(link, Enumerable.Repeat(term, 510)) + test;

        var result = Run($"{Schema}query q() {{ from x in A where {expression} select x }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // A value is written by other methods than a condition, and a check by others than both.
    [Test]
    [Arguments("query q() { from x in A select { v = # } }", " && ", "x.id == 1")]
    [Arguments("query q() { from x in A select { v = # } }", " + ", "x.s")]
    [Arguments("query q() { from x in A order by # select x }", " + ", "x.id")]
    [Arguments("mutation m() { update A x where x.id == 1 set { x.id = # } }", " + ", "x.id")]
    [Arguments("query q() { from x in A where x.s# != x.s select x }", ".Trim()", "")]
    [Arguments("query q() { from x in A select { v = x.s# } }", ".Trim()", "")]
    [Arguments("entity B { id: Int @primary @check(# > 0) }", " | ", "id")]
    [Arguments("entity B { id: Int @primary @check(# > 0) }", " + ", "id")]
    [Arguments("entity B { id: Int @primary @check(#) }", " && ", "id > 0")]
    [Arguments("entity B { id: Int @primary @check(#) }", " || ", "id > 0")]
    public async Task The_longest_chain_builds_wherever_it_is_read(
        string place,
        string link,
        string term
    )
    {
        var expression = string.Join(link, Enumerable.Repeat(term, 510));

        var result = Run(Schema + place.Replace("#", expression));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_check_with_a_chain_of_five_hundred_terms_builds()
    {
        var expression = string.Join(" && ", Enumerable.Repeat("id > 0", 500));

        var result = Run($"module app\nentity B {{ id: Int @primary @check({expression}) }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // What is written around a chain adds levels that no link of the chain counts.
    [Test]
    [Arguments("(", ") == true")]
    [Arguments("x.id == 0 ? false : (", ")")]
    public async Task A_long_chain_inside_many_levels_is_reported(string open, string close)
    {
        var chain = string.Join(" && ", Enumerable.Repeat("x.id == 1", 500));
        var expression = Repeated(open, 40) + chain + Repeated(close, 40);

        var result = Run($"{Schema}query q() {{ from x in A where {expression} select x }}");

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
    }

    [Test]
    public async Task Parentheses_within_the_limit_build()
    {
        var expression = Repeated("(", 128) + "x.id == 1" + Repeated(")", 128);

        var result = Run($"{Schema}query q() {{ from x in A where {expression} select x }}");

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_shape_nested_too_deeply_is_reported()
    {
        var result = Run(
            Schema
                + "query q() { from x in A select x "
                + Repeated("{ next: ", Huge)
                + "{ id }"
                + Repeated("}", Huge)
                + " }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
    }

    [Test]
    public async Task A_member_path_too_long_is_reported()
    {
        var result = Run(
            Schema
                + "query q(n: Int) { from x in A where x."
                + Repeated("next.", Huge)
                + "id == n select x }"
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
    }

    // The name of a method is no member of the path.
    [Test]
    public async Task A_method_after_a_path_of_thirty_two_members_builds()
    {
        var result = Run(
            Schema
                + "query q(n: String) { from x in A where x."
                + Repeated("next.", 31)
                + "s.Trim() == n select x }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("s")]
    [Arguments("s.Trim()")]
    public async Task A_path_of_thirty_three_members_is_too_long(string end)
    {
        var result = Run(
            Schema
                + "query q(n: String) { from x in A where x."
                + Repeated("next.", 32)
                + end
                + " == n select x }"
        );

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("at most 32 members");
    }

    // The error is where the expression starts, not at what follows it.
    [Test]
    [Arguments("(", ") == true")]
    [Arguments("x.id == 0 ? false : (", ")")]
    public async Task An_expression_too_high_as_a_whole_is_reported_at_its_start(
        string open,
        string close
    )
    {
        var chain = string.Join(" && ", Enumerable.Repeat("x.id == 1", 500));
        var expression = Repeated(open, 40) + chain + Repeated(close, 40);

        var result = Run($"{Schema}query q() {{ from x in A where\n  {expression}\n select x }}");

        var start = result.Diagnostics[0].Location.GetLineSpan().StartLinePosition;

        await Assert.That((start.Line, start.Character)).IsEqualTo((3, 2));
    }

    // Arrays are all that nests in the JSON of a literal, and any depth of them is read.
    [Test]
    public async Task A_deeply_nested_json_literal_is_read()
    {
        var result = Run(
            "module app;\nentity A { id: Int @primary; j: Json; }\n"
                + "mutation m() { insert A a { a.id = 1; a.j = \""
                + Repeated("[", 200_000)
                + Repeated("]", 200_000)
                + "\" } }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // The compiler overflows its stack on a qualified name of twenty thousand parts in the generated code.
    [Test]
    [Arguments(34)]
    [Arguments(20_000)]
    public async Task A_type_name_of_into_too_long_is_reported(int parts)
    {
        var result = Run(Into(parts));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM001");
        // The snapshot holds the text of the file, as a string.
        await Assert
            .That(
                result
                    .GeneratedTrees.Where(x =>
                        !x.FilePath.EndsWith("__GoodbSchemaSnapshot.g.cs", StringComparison.Ordinal)
                    )
                    .Any(x => x.ToString().Contains("a.a.a."))
            )
            .IsFalse();
    }

    // As long as a member path, which is the alias and 32 members.
    [Test]
    public async Task A_type_name_of_into_within_the_limit_builds()
    {
        var result = Run(Into(33));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(result.GeneratedTrees.Any(x => x.ToString().Contains("a.a.a."))).IsTrue();
    }

    private static string Into(int parts) =>
        Schema
        + "query q() { from x in A select { id = x.id } into "
        + string.Join(".", Enumerable.Repeat("a", parts))
        + " }";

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
