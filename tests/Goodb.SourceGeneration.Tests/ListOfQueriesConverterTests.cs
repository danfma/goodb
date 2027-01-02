using System;
using System.Diagnostics;
using System.IO;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>128, #454: the converter moves the parentheses of each query that <c>also</c> joins around the list.</summary>
public sealed class ListOfQueriesConverterTests
{
    private const string Former = """
        module app

        entity A {
          id: Int @primary
          also: Int
        }

        # from e in (from a in A select { a.id }) also (from a in A select { a.id })
        query one_line() {
          from e in (from a in A select { a.id }) also (from a in A select { a.id }) select e
        }

        query names() {
          let a = (from x in A select { x.id })
          from e in a also a
          select { e.id; n = count(from y in a also (from x in A select { x.id }) where y.id == e.id) }
        }

        query nested() {
          from e in (
            from x in (from a in A select { a.id }) also (from a in A select { a.id })
            select x
          ) also (
            # the second
            from a in A
            select { a.id } # its end
          )
            also (from a in A select { a.id })
          select e
        }

        query converted() {
          from e in (from a in A select { a.id } also from a in A select { a.id }) select { e.id }
        }

        query single() {
          from e in (from also in A select { also.id; x = (also.also) }) select e
        }

        """;

    private const string Converted = """
        module app

        entity A {
          id: Int @primary
          also: Int
        }

        # from e in (from a in A select { a.id }) also (from a in A select { a.id })
        query one_line() {
          from e in (from a in A select { a.id } also from a in A select { a.id }) select e
        }

        query names() {
          let a = (from x in A select { x.id })
          from e in (a also a)
          select { e.id; n = count(from y in (a also from x in A select { x.id }) where y.id == e.id) }
        }

        query nested() {
          from e in (
            from x in (from a in A select { a.id } also from a in A select { a.id })
            select x
            also  
            # the second
            from a in A
            select { a.id } # its end
          
            also from a in A select { a.id })
          select e
        }

        query converted() {
          from e in (from a in A select { a.id } also from a in A select { a.id }) select { e.id }
        }

        query single() {
          from e in (from also in A select { also.id; x = (also.also) }) select e
        }

        """;

    [Test]
    public async Task Moves_the_parentheses_of_a_schema_and_keeps_its_comments()
    {
        using var folder = new Folder();
        var file = folder.Write("app.goql", Former);
        var (exitCode, output) = folder.Convert();

        await Assert.That(output).DoesNotContain("left as it was");
        await Assert.That(exitCode).IsEqualTo(0);
        await Assert
            .That(WithoutBlanks(File.ReadAllText(file)))
            .IsEqualTo(WithoutBlanks(Converted));
        await Assert.That(folder.Convert().Output).IsEmpty();
    }

    [Test]
    public async Task Leaves_a_migration_as_it_was_applied()
    {
        const string migration =
            "module app\ncreate view V { from e in (from a in A select { a.id }) also (from a in A select { a.id }) select { e.id } }\n";

        using var folder = new Folder();
        var file = folder.Write("Migrations/0001_first.goml", migration);

        await Assert.That(folder.Convert().Output).IsEmpty();
        await Assert.That(File.ReadAllText(file)).IsEqualTo(migration);
    }

    [Test]
    public async Task Writes_the_texts_of_CSharp_and_the_examples_of_a_page()
    {
        const string code =
            "class C { string a = \"query q() { from e in (from a in A select { a.id }) also (from b in B select { b.id }) select e }\"; }";

        const string page =
            "Write `from e in a also b`.\n\n```goql\nquery q() { from e in (from a in A select { a.id }) also b select e }\n```\n";

        using var folder = new Folder();
        var source = folder.Write("C.cs", code);
        var guide = folder.Write("page.md", page);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(source))
            .IsEqualTo(code.Replace("}) also (from", "} also from"));

        await Assert
            .That(File.ReadAllText(guide))
            .IsEqualTo(
                "Write `from e in (a also b)`.\n\n```goql\nquery q() { from e in (from a in A select { a.id } also b) select e }\n```\n"
            );
    }

    private static string WithoutBlanks(string text) =>
        string.Join("\n", text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0));

    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory(
            "goodb-convert-lists-"
        );

        public string Write(string name, string text)
        {
            var path = Path.Combine(_directory.FullName, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);

            return path;
        }

        public (int ExitCode, string Output) Convert()
        {
            var start = new ProcessStartInfo(
                "dotnet",
                [ConverterTool.Executable, _directory.FullName]
            )
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            return process.ExitCode is 0 or 1
                ? (process.ExitCode, output)
                : throw new InvalidOperationException(output + error.GetAwaiter().GetResult());
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
