using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 087: tooling/convert-annotations rewrites removed PascalCase aggregate method calls into aggregate functions.
public sealed class AggregateConverterTests
{
    [Test]
    [Arguments(
        "module app;\n\nquery q() {\n  from c in Customer\n  where c.orders.Any()\n  select { orders = c.orders.Count() }\n}\n",
        "module app\n\nquery q() {\n  from c in Customer\n  where any(c.orders)\n  select { orders = count(c.orders) }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q() {\n  from c in Customer\n  where c.orders.Any(o => o.paid)\n  select { paid = c.orders.Count(o => o.paid) }\n}\n",
        "module app\n\nquery q() {\n  from c in Customer\n  where any(from o in c.orders where o.paid)\n  select { paid = count(from o in c.orders where o.paid) }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q(minimum: Decimal) {\n  from c in Customer\n  where c.orders.All(o => o.total >= minimum)\n  select c\n}\n",
        "module app\n\nquery q(minimum: Decimal) {\n  from c in Customer\n  where all(from o in c.orders select o.total >= minimum)\n  select c\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q() {\n  from c in Customer\n  select {\n    s = c.orders.Sum(o => o.total),\n    a = c.orders.Average(o => o.total),\n    lo = c.orders.Min(o => o.total),\n    hi = c.orders.Max(o => o.total)\n  }\n}\n",
        "module app\n\nquery q() {\n  from c in Customer\n  select {\n    s = sum(from o in c.orders select o.total)\n    a = average(from o in c.orders select o.total)\n    lo = min(from o in c.orders select o.total)\n    hi = max(from o in c.orders select o.total)\n  }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q() {\n  select (from o in Order where o.paid select o).Count()\n}\n",
        "module app\n\nquery q() {\n  select count(from o in Order where o.paid)\n}\n"
    )]
    [Arguments(
        "module app;\n\nentity Product { id: Int @primary; name: String; tags: Set<String> }\n\nquery q() {\n  from p in Product\n  where p.name.StartsWith(\"A\") && p.tags.Contains(\"x\")\n  select { n = p.tags.Count() }\n}\n",
        "module app\n\nentity Product { id: Int @primary; name: String; tags: Set<String> }\n\nquery q() {\n  from p in Product\n  where starts_with(p.name, \"A\") && \"x\" in p.tags\n  select { n = count(p.tags) }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q() {\n  from c in Customer\n  select { codes = (from o in c.orders select distinct o.code).Count() }\n}\n",
        "module app\n\nquery q() {\n  from c in Customer\n  select { codes = count(from o in c.orders select distinct o.code) }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q() {\n  from c in Customer\n  left join next in Customer on next.id == c.id + 1\n  select { n = next?.orders.Count() }\n}\n",
        "module app\n\nquery q() {\n  from c in Customer\n  left join next in Customer on next.id == c.id + 1\n  select { n = count(next?.orders) }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q(o: Int) {\n  from c in Customer\n  where c.orders.Any(o => o.total > 0)\n  select c\n}\n",
        "module app\n\nquery q(o: Int) {\n  from c in Customer\n  where any(from o1 in c.orders where o1.total > 0)\n  select c\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q() {\n  from c in Customer\n  select {\n    n = (from o in c.orders join p in Product on p.code == o.code select p.id).Count(v => c.orders.Any(p => p.quantity == v * 2))\n  }\n}\n",
        "module app\n\nquery q() {\n  from c in Customer\n  select {\n    n = count(from o in c.orders join p in Product on p.code == o.code let v = p.id where any(from p1 in c.orders where p1.quantity == v * 2))\n  }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery q(count: Int) {\n  from c in Customer\n  where c.orders.Any(count => count.total > 0 && count(count.items) > 0)\n  select c\n}\n",
        "module app\n\nquery q(count: Int) {\n  from c in Customer\n  where any(from count1 in c.orders where count1.total > 0 && count(count1.items) > 0)\n  select c\n}\n"
    )]
    public async Task Converts_and_is_idempotent(string before, string expected)
    {
        var (exitCode, converted, _) = Run("schema.goql", before);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);

        var (secondExit, secondConverted, _) = Run("schema.goql", converted);

        await Assert.That(secondExit).IsEqualTo(0);
        await Assert.That(secondConverted).IsEqualTo(expected);
    }

    [Test]
    [Arguments(
        "module app;\n\nquery broken() {\n  from c in Customer select { n = c.orders.Count()\n"
    )]
    [Arguments(
        "module app;\n\nquery broken() {\n  from c in Customer where c.orders.All() select c\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery broken() {\n  from c in Customer select { n = c.orders.Count(1) }\n}\n"
    )]
    public async Task Leaves_unreadable_or_invalid_aggregates_untouched_with_exit_code_1(
        string source
    )
    {
        var (exitCode, converted, output) = Run("broken.goql", source);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted).IsEqualTo(source);
        await Assert.That(output).IsNotEmpty();
    }

    [Test]
    public async Task Does_not_touch_CSharp_files_or_CSharp_markdown_blocks()
    {
        const string cs = """
            using System.Linq;
            public class Example {
                public int Run(int[] items) => items.Count() + items.Sum(x => x);
                public string Query = "from c in Customer select { n = c.orders.Count() }";
            }
            """;

        var (csExit, csConverted, _) = Run("Example.cs", cs);

        await Assert.That(csExit).IsEqualTo(0);
        await Assert.That(csConverted).IsEqualTo(cs);

        const string md = """
            ```csharp
            var count = items.Count();
            var any = items.Any(x => x > 0);
            ```

            ```goql
            query q() {
              from c in Customer
              select { n = c.orders.Count() }
            }
            ```
            """;

        var (mdExit, mdConverted, _) = Run("Guide.md", md);

        await Assert.That(mdExit).IsEqualTo(0);
        await Assert.That(mdConverted).Contains("var count = items.Count();");
        await Assert.That(mdConverted).Contains("var any = items.Any(x => x > 0);");
        await Assert.That(mdConverted).Contains("n = count(c.orders)");
    }

    [Test]
    public async Task Resolves_inner_scope_collision_before_renaming_lambda_parameter()
    {
        const string source = """
            module shop;

            query q() {
              from c in Customer
              where (from o in c.orders select o).Any(x => (from o in Product where o.id == x.id select o).Any())
              select c
            }
            """;

        const string expected = """
            module shop

            query q() {
              from c in Customer
              where any(from o in c.orders where any(from o1 in Product where o1.id == o.id))
              select c
            }
            """;

        var (exitCode, converted, _) = Run("collision.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Preserves_source_path_after_in_when_renaming_colliding_alias()
    {
        const string source = """
            module shop;

            query q() {
              from p in Parent
              where (from o in p.orders select o).Any(x => (from p in p.items where p.ok select p).Any())
              select p
            }
            """;

        const string expected = """
            module shop

            query q() {
              from p in Parent
              where any(from o in p.orders where any(from p1 in p.items where p1.ok))
              select p
            }
            """;

        var (exitCode, converted, _) = Run("source-path.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Renames_colliding_let_declaration_without_touching_its_rhs()
    {
        const string source = """
            module shop;

            query q() {
              from c in Customer
              where (from o in c.orders let x = o.total select o).Any(o => (from y in c.orders let x = y.total + x where x > 0 select y).Any())
              select c
            }
            """;

        const string expected = """
            module shop

            query q() {
              from c in Customer
              where any(from o in c.orders let x = o.total where any(from y in c.orders let x1 = y.total + x where x1 > 0))
              select c
            }
            """;

        var (exitCode, converted, _) = Run("let-collision.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Ignores_sql_block_contents_when_checking_readability_of_goml()
    {
        const string source = """
            migration 001_init

            postgres::sql {
              -- comment mentioning .Count( with unmatched " quote and ( paren
              SELECT 1;
            }
            """;

        var (exitCode, converted, output) = Run("001_init.goml", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(source);
        await Assert.That(output).IsEmpty();
    }

    [Test]
    public async Task Preserves_trailing_line_comment_before_appended_clause_or_let()
    {
        const string source = """
            module shop;

            query q() {
              from c in Customer
              where (
                from o in c.orders
                # keep active only
                select o
              ).Any(x => x.total > 0)
              select c
            }
            """;

        const string expected = """
            module shop

            query q() {
              from c in Customer
              where any(
                from o in c.orders
                # keep active only
                where o.total > 0)
              select c
            }
            """;

        var (exitCode, converted, _) = Run("comment.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Leaves_call_and_indexer_receivers_untouched()
    {
        const string source = """
            module shop

            query q() {
              from c in Customer
              select { a = foo(x).Count(); b = c.map[k].orders.Count() }
            }
            """;

        var (exitCode, converted, _) = Run("receivers.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(source);
    }

    [Test]
    public async Task Does_not_rename_qualified_names_after_double_colon()
    {
        const string source = """
            module shop;

            query q(tenant: String) {
              from c in Customer
              where c.orders.Any(tenant => tenant.code == session::tenant)
              select c
            }
            """;

        const string expected = """
            module shop

            query q(tenant: String) {
              from c in Customer
              where any(from tenant1 in c.orders where tenant1.code == session.tenant)
              select c
            }
            """;

        var (exitCode, converted, _) = Run("double-colon.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Avoids_names_declared_in_enclosing_parenthesized_subquery()
    {
        const string source = """
            module shop;

            query q() {
              from c in Customer
              select {
                items = (from o1 in c.orders where (from o in o1.lines select o.price).Any(o => o > 0) select o1 { id })
              }
            }
            """;

        const string expected = """
            module shop

            query q() {
              from c in Customer
              select {
                items = (from o1 in c.orders where any(from o in o1.lines let o2 = o.price where o2 > 0) select o1 { id })
              }
            }
            """;

        var (exitCode, converted, _) = Run("enclosing-subquery.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Leaves_double_colon_qualified_receiver_untouched()
    {
        const string source = """
            module shop

            query q() {
              from c in Customer
              select { n = session::tags.Count() }
            }
            """;

        var (exitCode, converted, _) = Run("qualified-receiver.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(source.Replace("session::", "session."));
    }

    [Test]
    public async Task Preserves_shape_member_names_matching_renamed_lambda_parameter()
    {
        const string source = """
            module shop;

            query q() {
              from c in Customer
              where (from o in c.orders select o).Any(id => (from p in id.items select p { id }).Any())
              select c
            }
            """;

        const string expected = """
            module shop

            query q() {
              from c in Customer
              where any(from o in c.orders where any(from p in o.items select p { id }))
              select c
            }
            """;

        var (exitCode, converted, _) = Run("shape-member.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Handles_newline_separated_fields_and_nested_calls_inside_shapes_during_rename()
    {
        const string source = """
            module shop;

            query q() {
              from c in Customer
              where (from o in c.orders select o).Any(id => (from p in id.items select p {
                title
                id
                label = fn(p.a, id)
                sub = (from q in p.subs order by q.a, id.b select {
                  first = 1
                  id = id.total
                })
              }).Any())
              select c
            }
            """;

        const string expected = """
            module shop

            query q() {
              from c in Customer
              where any(from o in c.orders where any(from p in o.items select p {
                title
                id
                label = fn(p.a, o)
                sub = (from q in p.subs order by q.a, o.b select {
                  first = 1
                  id = o.total
                })
              }))
              select c
            }
            """;

        var (exitCode, converted, _) = Run("newline-shape.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    [Test]
    public async Task Renames_shorthand_member_inside_select_distinct_composition()
    {
        const string source = """
            module shop;

            query q(x: Decimal) {
              from c in Customer
              where (from o in c.orders select o.total).Any(x => (from p in Product select distinct { x }).Any())
              select c
            }
            """;

        const string expected = """
            module shop

            query q(x: Decimal) {
              from c in Customer
              where any(from o in c.orders let x1 = o.total where any(from p in Product select distinct { x1 }))
              select c
            }
            """;

        var (exitCode, converted, _) = Run("distinct-composition.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    private static (int ExitCode, string Converted, string Output) Run(string name, string text)
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-087-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var start = new ProcessStartInfo("dotnet", [ConverterTool.Executable, file])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode is not (0 or 1))
            {
                throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
            }

            return (process.ExitCode, File.ReadAllText(file), output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
