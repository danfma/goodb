using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 114: tooling/convert-annotations --one-row writes the word in each 'returning' that gave one row.
public sealed class OneRowConverterTests
{
    [Test]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { update Book b where b.id == id set { b.n = 1 } returning b }\n",
        "module app;\n\nmutation m(id: Int) { update Book b where b.id == id set { b.n = 1 } returning one b }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { delete shop.Book b where b.id == id returning { b.id } }\n",
        "module app;\n\nmutation m(id: Int) { delete shop.Book b where b.id == id returning one { b.id } }\n"
    )]
    [Arguments(
        "module app;\n\ngroup g {\n  mutation m(id: Int) {\n    atomic {\n      with n = (update Book b where b.id == id set { b.n = 1 } returning b.n)\n      delete Item i where i.id == n returning i.id\n    }\n  }\n}\n",
        "module app;\n\ngroup g {\n  mutation m(id: Int) {\n    atomic {\n      with n = (update Book b where b.id == id set { b.n = 1 } returning one b.n)\n      delete Item i where i.id == n returning one i.id\n    }\n  }\n}\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { delete Book one where one.id == id returning one.id }\n",
        "module app;\n\nmutation m(id: Int) { delete Book one where one.id == id returning one one.id }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(take: Int) { delete Item i where i.n > take returning i.id }\n",
        "module app;\n\nmutation m(take: Int) { delete Item i where i.n > take returning one i.id }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(update: Int) { delete Item i where update == i.id returning i.id }\n",
        "module app;\n\nmutation m(update: Int) { delete Item i where update == i.id returning one i.id }\n"
    )]
    public async Task A_write_that_gave_one_row_says_so(string before, string expected)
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
        "module app;\n\nmutation m(id: Int) { update Book b where b.id == id set { b.n = 1 } returning one b }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { update Book b where b.id == id set { b.n = 1 } }\n"
    )]
    [Arguments("module app;\n\nmutation m(id: Int) { insert Book b { b.id = id } returning b }\n")]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { insert Book b matched by b.id { b.id = id } else update { b.n = 1 } returning b }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { update Book b matched by b.id == id { b.n = 1 } else insert same { b.id = id } returning b }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(n: Int) { update Book b where b.n > n order by b.id take 5 set { b.n = 1 } returning b }\n"
    )]
    [Arguments(
        "module app;\n\nmutation m(id: Int) { update Book b where b.id == id set { b.n = 1 }\n  insert Item i { i.id = id } returning i }\n"
    )]
    [Arguments("module app;\n\nquery q() { from b in Book where b.id == 1 select b }\n")]
    public async Task What_gives_what_it_gave_is_left_as_it_is(string source)
    {
        var (exitCode, converted, _) = Run("schema.goql", source);

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(converted).IsEqualTo(source);
    }

    [Test]
    public async Task The_language_inside_csharp_and_markdown_is_converted_too()
    {
        const string unit = "mutation m(id: Int) { delete Book b where b.id == id returning b }";

        var (_, csharp, _) = Run(
            "Sample.cs",
            $"var schema = \"\"\"\n    module app\n    {unit}\n    \"\"\";\nvar other = \"returning b\";\n"
        );

        var (_, page, _) = Run("Guide.md", $"Text: returning b.\n\n```goql\n{unit}\n```\n");

        await Assert.That(csharp).Contains("returning one b }");
        await Assert.That(csharp).Contains("\"returning b\"");
        await Assert.That(page).Contains("returning one b }");
        await Assert.That(page).StartsWith("Text: returning b.");
    }

    private static (int ExitCode, string Converted, string Output) Run(string name, string text)
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-114-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var start = new ProcessStartInfo(
                "dotnet",
                [ConverterTool.Executable, "--one-row", file]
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
}
