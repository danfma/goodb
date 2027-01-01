using System;
using System.Diagnostics;
using System.IO;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>101, #348: the converter writes <c>nulls: same</c> as <c>distinct_nulls: false</c>.</summary>
public sealed class DistinctNullsConverterTests
{
    [Test]
    [Arguments("unique(shop, code, nulls: same)", "unique(shop, code, distinct_nulls: false)")]
    [Arguments("unique(shop, code, nulls : same )", "unique(shop, code, distinct_nulls : false )")]
    // One member alone: what stands on the member itself takes no such argument.
    [Arguments("unique(code, nulls: same)", "unique(code, distinct_nulls: false)")]
    [Arguments("unique(code, distinct_nulls: true)", "unique(code, distinct_nulls: true)")]
    [Arguments(
        "unique(fold(code), nulls: same, where: shop > (1 + 1), name: \"nulls: same\")",
        "unique(fold(code), distinct_nulls: false, where: shop > (1 + 1), name: \"nulls: same\")"
    )]
    [Arguments(
        "unique(code, where: (shop > 1), nulls: /* one */ same)",
        "unique(code, where: (shop > 1), distinct_nulls: /* one */ false)"
    )]
    public async Task Writes_the_argument_of_a_unique(string before, string after)
    {
        var schema =
            "module app\n\n# nulls: same\nentity T {\n  id: Int @primary\n  shop: Int\n  code: String?\n  nulls: Int\n\n"
            + $"  rules {{\n    {before}\n  }}\n}}\n";

        using var folder = new Folder();
        var file = folder.Write("app.goql", schema);
        var (exitCode, output) = folder.Convert();

        await Assert.That(output).DoesNotContain("left as it was");
        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(File.ReadAllText(file)).IsEqualTo(schema.Replace(before, after));
        await Assert.That(folder.Convert().Output).IsEmpty();
    }

    [Test]
    public async Task Writes_every_change_of_a_migration_and_no_SQL()
    {
        const string migration = """
            module app
            create entity T { id: Int @primary; shop: Int; code: String?; rules { unique(shop, code, nulls: same) } }
            alter entity U {
              remove unique(a, b, nulls: same)
              add unique(a, c, nulls: same, where: a > 1)
              adopt unique(b, nulls: same, name: "by_b")
            }
            create @materialized view V { from t in T select { t.code } rules { unique(code, nulls: same) } }
            postgres::sql { SELECT 'unique(a, nulls: same)' }

            """;

        using var folder = new Folder();
        var file = folder.Write("Migrations/0001_first.goml", migration);
        var (exitCode, output) = folder.Convert();

        await Assert.That(output).Contains("run 'goodb migration lock'");
        await Assert.That(exitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                migration
                    .Replace("nulls: same", "distinct_nulls: false")
                    .Replace("'unique(a, distinct_nulls: false)'", "'unique(a, nulls: same)'")
            );
    }

    [Test]
    public async Task Writes_the_texts_of_a_CSharp_file_and_none_of_its_code()
    {
        const string text = """
            internal static class Rules
            {
                public const string One = "unique(shop, code, nulls: same)";
                public static string Of(string member) => $"rules {{ unique({member}, nulls: same) }}";
                public static string Name(string same) => unique(nulls: same);
                private static string unique(string nulls) => nulls;
            }
            """;

        using var folder = new Folder();
        var file = folder.Write("Rules.cs", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(
                text.Replace("code, nulls: same", "code, distinct_nulls: false")
                    .Replace("{member}, nulls: same", "{member}, distinct_nulls: false")
            );
    }

    [Test]
    public async Task Writes_the_blocks_and_the_code_spans_of_a_page()
    {
        const string text = """
            A `unique(shop, code, nulls: same)` is an index; unique(a, nulls: same) here is a sentence.

            ```goql
            entity T { id: Int @primary; code: String?; rules { unique(code, nulls: same) } }
            ```

            """;

        using var folder = new Folder();
        var file = folder.Write("page.md", text);

        await Assert.That(folder.Convert().ExitCode).IsEqualTo(0);

        await Assert
            .That(File.ReadAllText(file))
            .IsEqualTo(text.Replace("code, nulls: same", "code, distinct_nulls: false"));
    }

    /// <summary>A folder of its own, which the converter takes whole.</summary>
    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory(
            "goodb-convert-nulls-"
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
