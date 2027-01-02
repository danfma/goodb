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

    [Test]
    [Arguments("delete from item where id = @id returning id")]
    [Arguments("DELETE FROM Item i WHERE i.id = @id RETURNING i.id")]
    [Arguments("delete from Item i where i.id = @id returning i.id")]
    [Arguments("delete from only shop.item as i using other o where o.id = i.id returning i.*")]
    [Arguments("update item set n = n + 1 where id = @id returning n")]
    [Arguments("UPDATE item i SET n = n + 1 WHERE i.id = @id RETURNING n")]
    [Arguments("update shop.Item i set n = n + 1 where i.id = @id returning i.n")]
    [Arguments("update Item i set tags = '{}' where i.id = @id returning i.id")]
    [Arguments("update Item as i set (a, b) = (1, 2) where i.id = @id returning i.a")]
    [Arguments("insert into item (id) values (1) on conflict (id) do update set n = 1 returning n")]
    [Arguments("with d as (delete from item where id = @id returning id) select id from d")]
    [Arguments("the update of a row, returning it")]
    [Arguments("Could not update the order, returning it")]
    [Arguments("delete FROM item where id = @id returning id")]
    [Arguments("delete From Item i where i.id = @id returning i.id")]
    [Arguments("Could not delete Item x before returning it")]
    public async Task Plain_sql_and_prose_are_left_as_they_are(string text)
    {
        foreach (var (name, source) in Placed(text))
        {
            var (exitCode, converted, output) = Run(name, source);

            await Assert.That(converted).IsEqualTo(source);
            await Assert.That(output).IsEmpty();
            await Assert.That(exitCode).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(
        "var a =\n    $\"update {table} set n = n + 1 where id = {id} returning n\"\n    + \" , id\";\n"
    )]
    [Arguments(
        "var a = $\"\"\"\n    update {table}\n    set n = n + 1\n    where id = {id}\n    returning n\n    \"\"\";\n"
    )]
    [Arguments("var a = @\"\ndelete from \"\"Item\"\" i\nwhere i.id = @id\nreturning i.id\";\n")]
    public async Task Plain_sql_is_left_as_it_is_in_every_string_of_csharp(string source)
    {
        var (exitCode, converted, output) = Run("Sample.cs", source);

        await Assert.That(converted).IsEqualTo(source);
        await Assert.That(output).IsEmpty();
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("update shop.Item i set { i.n = 1 } where i.id == id returning i.n")]
    [Arguments("update Item i where i.id == id set { i.n = 1 } returning i")]
    [Arguments("delete Item i where i.id == id returning { i.id }")]
    [Arguments("delete shop.Item i returning i")]
    [Arguments("update Item i where i.n == set set { i.n = 1 } returning i")]
    public async Task A_whole_statement_of_the_language_is_converted_wherever_it_stands(string text)
    {
        foreach (var (name, source) in Placed(text))
        {
            var (exitCode, converted, output) = Run(name, source);

            await Assert
                .That(converted)
                .IsEqualTo(source.Replace(" returning ", " returning one "));

            await Assert.That(output).DoesNotContain("left as it was");
            await Assert.That(exitCode).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(
        "var a = $$\"\"\"\n    update {{type}} i\n    set { i.n = {{n}} }\n    returning i\n    \"\"\";\n"
    )]
    [Arguments("var a = $\"update Item i set {{ i.n = {n} }} returning i\";\n")]
    [Arguments("var a = \"update Item i set { i.n = 1 } \"\n    + \"returning i\";\n")]
    public async Task The_language_is_converted_in_every_string_of_csharp(string source)
    {
        var (exitCode, converted, _) = Run("Sample.cs", source);

        await Assert.That(converted).IsEqualTo(source.Replace("returning i", "returning one i"));
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    [Arguments("\"delete item i where i.id == id returning i.id\"")]
    [Arguments("\"delete Item where Id = 1 returning Id\"")]
    [Arguments("\"update item i set { i.n = 1 } returning i\"")]
    [Arguments("$\"update Item i set {values} returning i\"")]
    [Arguments("$\"update Item i {clauses} returning i\"")]
    [Arguments("$\"delete {row} where i.id = 1 returning i.id\"")]
    // The text of a 'string.Format', whose values may be those of SQL.
    [Arguments("\"update Item i set {0} where i.id = 1 returning i.id\"")]
    public async Task A_doubt_is_left_as_it_is_and_listed(string literal)
    {
        var source = $"// A comment.\nvar a = {literal};\n";
        var (exitCode, converted, output) = Run("Sample.cs", source);

        await Assert.That(converted).IsEqualTo(source);
        await Assert.That(output).Contains("Sample.cs:2: left as it was");
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    public async Task A_doubt_in_a_page_names_its_line()
    {
        const string source =
            "Text.\n\n```\n\ndelete item i where i.id == id returning i\n```\n\nSee `delete Item where x returning x`.\n";

        var (exitCode, converted, output) = Run("Guide.md", source);

        await Assert.That(converted).IsEqualTo(source);
        await Assert.That(output).Contains("Guide.md:5: left as it was");
        await Assert.That(output).Contains("Guide.md:8: left as it was");
        await Assert.That(exitCode).IsEqualTo(1);
    }

    [Test]
    public async Task Each_statement_of_a_batch_is_read_by_itself()
    {
        const string source =
            "var a = \"\"\"\n    delete from item where id = 1 returning id;\n    delete Item i where i.id == 1 returning i\n    \"\"\";\n";

        var (exitCode, converted, _) = Run("Sample.cs", source);

        await Assert
            .That(converted)
            .IsEqualTo(source.Replace("returning i\n", "returning one i\n"));

        await Assert.That(exitCode).IsEqualTo(0);
    }

    private static (string Name, string Source)[] Placed(string text) =>
        [
            ("Sample.cs", $"var a = \"{text}\";\n"),
            ("Raw.cs", $"var a = \"\"\"\n    {text}\n    \"\"\";\n"),
            ("Guide.md", $"Text `{text}` and\n\n```\n{text}\n```\n"),
        ];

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
