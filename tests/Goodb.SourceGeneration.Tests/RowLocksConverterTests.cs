using System;
using System.Diagnostics;
using System.IO;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>121, #426: the converter writes <c>for update</c> as the <c>lock</c> that is the same in SQL.</summary>
public sealed class RowLocksConverterTests
{
    [Test]
    [Arguments("for update", "lock j to delete")]
    [Arguments("for no key update", "lock j to update")]
    [Arguments("for share nowait", "lock j to read nowait")]
    [Arguments("for  key\n  share skip  locked", "lock j to keep skip locked")]
    [Arguments("for update of o", "lock o to delete")]
    [Arguments(
        "for update of j, o skip locked",
        "lock j to delete skip locked\n  lock o to delete skip locked"
    )]
    public async Task Writes_each_form_as_the_same_lock(string before, string after)
    {
        var schema = $$"""
            module app

            # for update
            query q(for: Int) {
              from j in Job
              join o in Owner on o.id == (j.for)
              where j.for == for && count(from x in j.items) > 0
              {{before}}
              select { j.id; note = "for update" }
            }

            postgres::sql { SELECT 1 FROM job for update }

            """;

        using var folder = new Folder();
        var file = folder.Write("app.goql", schema);
        var (exitCode, output) = folder.Convert();

        await Assert.That(output).DoesNotContain("left as it was");
        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(schema.Replace($"  {before}\n", $"  {after}\n"));

        await Assert.That(folder.Convert().Output).IsEmpty();
    }

    [Test]
    public async Task Leaves_a_clause_with_a_comment_inside_and_says_so()
    {
        const string schema =
            "query q() {\n  from j in Job\n  for update # the job\n    skip locked\n  select j\n}\n";

        using var folder = new Folder();
        var file = folder.Write("app.goql", schema);
        var (exitCode, output) = folder.Convert();

        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains(":3: left as it was: a comment");
        await Assert.That(File.ReadAllText(file)).IsEqualTo(schema);
    }

    [Test]
    public async Task Writes_the_texts_of_a_CSharp_file_that_are_queries_and_no_others()
    {
        const string text = """
            internal static class Texts
            {
                public const string One = "query q() { from j in Job for update of j, o nowait select j }";
                public const string Sql = "select id from job for update skip locked";
                public const string Said = "held for update of the row";
            }
            """;

        using var folder = new Folder();
        var file = folder.Write("Texts.cs", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                text.Replace(
                    "for update of j, o nowait",
                    "lock j to delete nowait lock o to delete nowait"
                )
            );
    }

    [Test]
    public async Task Writes_the_blocks_of_a_page_and_no_sentence()
    {
        const string text = """
            A row is held for update of its key, as `for update` says.

            ```goql
            query q() {
              from j in Job
              for share
              select j
            }
            ```

            """;

        using var folder = new Folder();
        var file = folder.Write("page.md", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(text.Replace("  for share", "  lock j to read"));
    }

    /// <summary>A folder of its own, which the converter takes whole.</summary>
    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory(
            "goodb-convert-locks-"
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
