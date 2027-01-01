using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// 120: tooling/convert-annotations --join-paths writes the path that an 'on' says again.
public sealed class JoinPathConverterTests
{
    private const string Schema = """
        module app

        entity Owner { id: Int @primary; name: String; jobs: Bag<Job>(owner: owner); company: Company }
        entity Company { id: Int @primary }
        entity Job {
          id: Int @primary
          room: Int
          owner: Owner
          backup: Owner?
          desk: Desk? by (room shared, number)
        }
        entity Desk { room: Int; number: Int; rules { primary(room, number) } }
        entity Pair { id: Int @primary; first: Owner; second: Owner }

        """;

    [Test]
    [Arguments("join o in Owner on o.id == j.owner.id", "join o in j.owner")]
    [Arguments(
        "join o in Owner\n    on j.owner.id == o.id\n  where o.id > 1",
        "join o in j.owner\n  where o.id > 1"
    )]
    [Arguments("left join o in app.Owner on o.id == j.backup.id", "left join o in j.backup")]
    [Arguments(
        "join o in Owner on o.id == j.owner.id && o.name == \"a\" && j.id > 1",
        "join o in j.owner on o.name == \"a\" && j.id > 1"
    )]
    [Arguments(
        "join o in Owner on o.name == \"a\" && (j.id > 1 || j.id < 0) && o.id == j.owner.id",
        "join o in j.owner on o.name == \"a\" && (j.id > 1 || j.id < 0)"
    )]
    [Arguments(
        "join o in Owner on o.id == j.owner.id join c in Company on c.id == o.company.id",
        "join o in j.owner join c in o.company"
    )]
    [Arguments(
        "left join o in Owner on o.id == j.backup.id left join c in Company on c.id == o?.company.id",
        "left join o in j.backup left join c in o.company"
    )]
    [Arguments("join c in Company on c.id == j.owner.company.id", "join c in j.owner.company")]
    [Arguments(
        "join d in Desk on d.room == j.room && d.number == j.desk.number",
        "join d in j.desk"
    )]
    [Arguments(
        "join d in Desk on d.room > 1 && d.room == j.room && d.number == j.desk.number",
        "join d in j.desk on d.room > 1"
    )]
    [Arguments(
        "join d in Desk on d.room == j.room && d.number == j.desk.number && d.room > 1",
        "join d in j.desk on d.room > 1"
    )]
    [Arguments(
        "join d in Desk on d.room == j.room && d.room > 1 && d.number == j.desk.number",
        "join d in j.desk on d.room > 1"
    )]
    [Arguments(
        "join d in Desk on d.room > 1 && d.room == j.room && d.room < 9 && d.number == j.desk.number",
        "join d in j.desk on d.room > 1 && d.room < 9"
    )]
    [Arguments(
        "join o in Owner on o.id == j.owner.id join k in Job on k.owner.id == o.id",
        "join o in j.owner join k in o.jobs"
    )]
    [Arguments(
        "join o in Owner on o.id == j.owner.id\n  lock o to keep skip locked",
        "join o in j.owner\n  lock o to keep skip locked"
    )]
    [Arguments(
        "join o in Owner on o.name == \"a\" && o.id == j.owner.id lock j.owner.company to keep",
        "join o in j.owner on o.name == \"a\" lock j.owner.company to keep"
    )]
    // Parentheses around the whole condition, or around a part of it, say nothing.
    [Arguments("join o in Owner on (o.id == j.owner.id)", "join o in j.owner")]
    [Arguments("join o in Owner on ((j.owner.id == o.id))", "join o in j.owner")]
    [Arguments(
        "join o in Owner on (o.id == j.owner.id && o.name == \"a\")",
        "join o in j.owner on o.name == \"a\""
    )]
    [Arguments(
        "join o in Owner on (o.name == \"a\" && (j.id > 1 || j.id < 0) && o.id == j.owner.id)",
        "join o in j.owner on o.name == \"a\" && (j.id > 1 || j.id < 0)"
    )]
    [Arguments(
        "join o in Owner on (o.id == j.owner.id) && o.name == \"a\"",
        "join o in j.owner on o.name == \"a\""
    )]
    [Arguments(
        "join o in Owner on (o.id == j.owner.id) join c in Company on (c.id == o.company.id)",
        "join o in j.owner join c in o.company"
    )]
    [Arguments(
        "join o in Owner on(o.name == \"a\" && o.id == j.owner.id)",
        "join o in j.owner on o.name == \"a\""
    )]
    public async Task A_relation_that_is_said_again_is_a_path(string joins, string expected)
    {
        var (exitCode, converted, _) = Run("schema.goql", Query(joins));

        await Assert.That(converted).IsEqualTo(Query(expected));
        await Assert.That(exitCode).IsEqualTo(0);

        var (_, again, _) = Run("schema.goql", converted);

        await Assert.That(again).IsEqualTo(converted);
    }

    [Test]
    [Arguments("join o in Owner on o.id == j.owner.id || j.id == 1")]
    [Arguments("join d in Desk on d.number == j.desk.number")]
    [Arguments("join o in Owner on (o.id == j.owner.id || j.id == 1)")]
    [Arguments("join o in Owner on (o.id == j.owner.id) || (j.id == 1)")]
    [Arguments("join o in Owner on (o.id == j.id)")]
    [Arguments("join o in Owner on o.id == j.id")]
    [Arguments("join o in Owner on o.id > j.owner.id")]
    [Arguments("join o in Owner on o.id == j.owner.id + 1")]
    [Arguments(
        "join p in Pair on p.id == j.id join o in Owner on o.id == p.first.id && o.id == p.second.id"
    )]
    [Arguments("join k in Job on k.owner.id == j.owner.id")]
    [Arguments("join o in Missing on o.id == j.owner.id")]
    [Arguments("join o in j.owner on o.id == j.owner.id")]
    public async Task What_no_one_path_says_stays(string joins)
    {
        var (exitCode, converted, _) = Run("schema.goql", Query(joins));

        await Assert.That(converted).IsEqualTo(Query(joins));
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task A_comment_in_the_condition_is_not_lost()
    {
        var text = Query("join o in Owner on o.id == j.owner.id # why\n && o.id > 1");
        var (exitCode, converted, output) = Run("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("write 'join o in j.owner' by hand");
    }

    [Test]
    [Arguments("module app\n\nentity A { id: Int @primary; b: Set<B }\n")]
    [Arguments("module app\n\nentity A { id: Int @primary; b: B by (id shared with }\n")]
    [Arguments("module app\n\nentity A { b: Set<B>(owner: }\n")]
    [Arguments("module app\n\nquery q() { from a in A join b in B on b.id ==")]
    [Arguments("module app\n\nquery q() { from a in A join b in B on")]
    [Arguments("module app\n\nalias Code = other.")]
    public async Task A_text_that_is_not_finished_stays(string text)
    {
        var (exitCode, converted, _) = Run("schema.goql", text);

        await Assert.That(converted).IsEqualTo(text);
        await Assert.That(exitCode).IsEqualTo(0);
    }

    [Test]
    public async Task A_migration_keeps_what_it_says()
    {
        var text = Query("join o in Owner on o.id == j.owner.id");
        var (_, converted, _) = Run("0001_first.goml", text);

        await Assert.That(converted).IsEqualTo(text);
    }

    [Test]
    public async Task The_language_inside_csharp_and_markdown_is_converted_too()
    {
        const string unit =
            "query q() { from j in Job join o in Owner on o.id == j.owner.id select { j.id } }";

        var (_, csharp, _) = Run(
            "Sample.cs",
            $"var schema = \"\"\"\n{Schema}\n\"\"\";\nvar unit = \"{unit}\";\n"
        );

        var (_, page, _) = Run(
            "Guide.md",
            $"Text.\n\n```goql\n{Schema}```\n\nThen:\n\n```goql\n{unit}\n```\n"
        );

        await Assert.That(csharp).Contains("join o in j.owner select");
        await Assert.That(page).Contains("join o in j.owner select");
    }

    // The 'update' of a lock changes nothing, and 'j' is still the row of 'from' after it.
    [Test]
    [Arguments("lock j to update")]
    [Arguments("for no key update of j")]
    public async Task What_the_result_joins_after_a_lock_is_converted(string clause)
    {
        string Unit(string join) =>
            $"{Schema}query q() {{\n  from j in Job\n  {clause}\n  select j {{ id; n = (from d in Desk {join} select o.id) }}\n}}\n";

        var (_, converted, _) = Run("schema.goql", Unit("join o in Owner on o.id == j.owner.id"));

        await Assert.That(converted).IsEqualTo(Unit("join o in j.owner"));
    }

    private static string Query(string joins) =>
        $"{Schema}query q() {{\n  from j in Job\n  {joins}\n  select {{ j.id }}\n}}\n";

    private static (int ExitCode, string Converted, string Output) Run(string name, string text)
    {
        var directory = Directory.CreateTempSubdirectory("goodb-convert-120-");

        try
        {
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var start = new ProcessStartInfo(
                "dotnet",
                [ConverterTool.Executable, "--join-paths", file]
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
