using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 081: tooling/convert-annotations --explicit-streams rewrites queries with 'from' and terminal plain inserts.
public sealed class ExplicitStreamsConverterTests
{
    private static readonly Lazy<string> Converter = new(Build);

    [Test]
    [Arguments(
        "module app;\n\nquery books() {\n  from b in Book order by b.id select b\n}\n",
        "module app;\n\nstream query books() {\n  from b in Book order by b.id select b\n}\n"
    )]
    [Arguments(
        "module app;\n\ngroup catalog {\n  query books() {\n    from b in Book select b\n  }\n}\n",
        "module app;\n\ngroup catalog {\n  stream query books() {\n    from b in Book select b\n  }\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery total() {\n  select (from b in Book select b).Count()\n}\n",
        "module app;\n\nquery total() {\n  select (from b in Book select b).Count()\n}\n"
    )]
    [Arguments(
        "module app;\n\nquery with_let() {\n  let n = (from b in Book select b).Count()\n  select n\n}\n",
        "module app;\n\nquery with_let() {\n  let n = (from b in Book select b).Count()\n  select n\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id }\n}\n",
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id } returning b\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id } returning b.id\n}\n",
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id } returning b.id\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id } returning { b.id }\n}\n",
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id } returning { b.id }\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id };\n}\n",
        "module app;\n\nmutation add_book(id: Uuid) {\n  insert Book b { b.id = id } returning b;\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation add_other(id: Uuid) {\n  insert catalog.Book b { b.id = id }\n}\n",
        "module app;\n\nmutation add_other(id: Uuid) {\n  insert catalog.Book b { b.id = id } returning b\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation try_add(id: Uuid, code: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code }\n  else discard\n}\n",
        "module app;\n\nmutation try_add(id: Uuid, code: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code }\n  else discard returning b\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation upsert(id: Uuid, code: String, title: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.title = title }\n  else update { b.title = title }\n}\n",
        "module app;\n\nmutation upsert(id: Uuid, code: String, title: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.title = title }\n  else update { b.title = title } returning b\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation upsert_same(id: Uuid, code: String, title: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.title = title }\n  else update same except b.id if b.title != title\n}\n",
        "module app;\n\nmutation upsert_same(id: Uuid, code: String, title: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.title = title }\n  else update same except b.id if b.title != title returning b\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation upsert_returning(id: Uuid, code: String, title: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.title = title }\n  else update { b.title = title }\n  returning b\n}\n",
        "module app;\n\nmutation upsert_returning(id: Uuid, code: String, title: String) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.title = title }\n  else update { b.title = title }\n  returning b\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation bulk(items: List<BookItem>) {\n  insert Book b from row in items { b.id = row.id }\n}\n",
        "module app;\n\nmutation bulk(items: List<BookItem>) {\n  insert Book b from row in items { b.id = row.id }\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation update_or_insert(id: Uuid, code: String) {\n  update Book b matched by b.code { b.code = code } else insert { b.id = id, b.code = code }\n}\n",
        "module app;\n\nmutation update_or_insert(id: Uuid, code: String) {\n  update Book b matched by b.code { b.code = code } else insert { b.id = id, b.code = code }\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation pair(a: Uuid, b: Uuid) {\n  atomic {\n    with u = (insert Author u { u.id = a })\n    insert Book x { x.id = b, x.author = u }\n  }\n}\n",
        "module app;\n\nmutation pair(a: Uuid, b: Uuid) {\n  atomic {\n    with u = (insert Author u { u.id = a })\n    insert Book x { x.id = b, x.author = u } returning x\n  }\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation two(a: Uuid, b: Uuid) {\n  insert Log l { l.id = a }\n  insert Book x { x.id = b }\n}\n",
        "module app;\n\nmutation two(a: Uuid, b: Uuid) {\n  insert Log l { l.id = a }\n  insert Book x { x.id = b } returning x\n}\n"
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
    [Arguments("module app;\n\nquery broken() {\n  from b in Book select b\n")]
    [Arguments("module app;\n\nquery broken() {\n  /* unclosed\n  from b in Book select b\n}\n")]
    [Arguments(
        "module app;\n\nquery good() { from b in Book select b }\nmutation bad() { insert Book b { b.id = \"unclosed }\n"
    )]
    [Arguments(
        "module app;\n\nmutation legacy(id: Uuid) {\n  insert Book b { b.id = id }\n  on conflict ignore\n}\n"
    )]
    public async Task Leaves_unreadable_file_untouched_with_exit_code_1(string source)
    {
        var (exitCode, converted, output) = Run("broken.goql", source);

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(converted).IsEqualTo(source);
        await Assert.That(output).IsNotEmpty();
    }

    [Test]
    public async Task Converts_embedded_GoodbQL_in_CSharp_and_Markdown()
    {
        const string cs = """"
            var schema = """
                module app;
                query list() { from b in Book select b }
                mutation add(id: Uuid) { insert Book b { b.id = id } }
                """;
            var msg = "not a query";
            """";

        var (csExit, csConverted, _) = Run("Sample.cs", cs);

        await Assert.That(csExit).IsEqualTo(0);
        await Assert.That(csConverted).Contains("stream query list()");
        await Assert.That(csConverted).Contains("insert Book b { b.id = id } returning b");
        await Assert.That(csConverted).Contains("\"not a query\"");

        const string md = """
            ```goql
            query list() { from b in Book select b }
            mutation add(id: Uuid) { insert Book b { b.id = id } }
            ```
            """;

        var (mdExit, mdConverted, _) = Run("Guide.md", md);

        await Assert.That(mdExit).IsEqualTo(0);
        await Assert.That(mdConverted).Contains("stream query list()");
        await Assert.That(mdConverted).Contains("insert Book b { b.id = id } returning b");
    }

    [Test]
    public async Task Untagged_markdown_block_without_GoodbQL_units_is_ignored()
    {
        const string md = """
            ```
            1) plain text with unbalanced (paren
            ```

            ```text
            unclosed "quote in log output
            ```
            """;

        var (exitCode, converted, output) = Run("Notes.md", md);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(md);
        await Assert.That(output).IsEmpty();
    }

    [Test]
    [Arguments(
        "module app;\n\nmutation touch(insert: Int) {\n  update Item x where x.count == insert set { x.count = 1 }\n}\n",
        "module app;\n\nmutation touch(insert: Int) {\n  update Item x where x.count == insert set { x.count = 1 }\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation upsert(id: Uuid, code: String, update: Int) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.price = update }\n  else update if b.price < update { b.price = update }\n}\n",
        "module app;\n\nmutation upsert(id: Uuid, code: String, update: Int) {\n  insert Book b matched by b.code { b.id = id, b.code = code, b.price = update }\n  else update if b.price < update { b.price = update } returning b\n}\n"
    )]
    public async Task Contextual_command_words_used_as_parameter_names_do_not_split_commands(
        string before,
        string expected
    )
    {
        var (exitCode, converted, _) = Run("schema.goql", before);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(expected);
    }

    private static (int ExitCode, string Converted, string Output) Run(string name, string text)
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-081-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var start = new ProcessStartInfo(
                "dotnet",
                [Converter.Value, "--explicit-streams", file]
            )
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

    private static string Build()
    {
        var output = Path.Combine(AppContext.BaseDirectory, "convert-explicit-streams");

        var start = new ProcessStartInfo(
            "dotnet",
            ["build", Script(), "--output", output, "--disable-build-servers"]
        )
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var said = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return process.ExitCode == 0
            ? Path.Combine(output, "convert-annotations.dll")
            : throw new InvalidOperationException(said + error.GetAwaiter().GetResult());
    }

    private static string Script([CallerFilePath] string here = "") =>
        Path.GetFullPath(
            Path.Combine(
                Path.GetDirectoryName(here)!,
                "../../tooling/convert-annotations/convert-annotations.cs"
            )
        );
}
