using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Tests.Authoring;

public class LockRefreshTests
{
    private static readonly string Stale = "sha256:" + new string('0', 64);

    [Test]
    public async Task The_stale_hashes_are_rewritten_and_nothing_else()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", "create module m;\n");
        directory.Put("0002_two.goml", "module m;\n# later\n");
        var kept = HashOf("create module m;\n");

        // A mark, the line ends of Windows and empty lines at the end, all of which stay.
        var before =
            "\uFEFFgoodb-migrations 1 naming=verbatim\r\n"
            + $"one {kept} 1\r\ntwo {Stale} 1\r\n\r\n";

        File.WriteAllBytes(
            Path.Combine(directory.Migrations, "migrations.lock"),
            Encoding.UTF8.GetBytes(before)
        );

        var result = Rewrite(directory);

        await Assert.That(result.Written).IsNotNull();

        var after = Encoding.UTF8.GetString(
            File.ReadAllBytes(Path.Combine(directory.Migrations, "migrations.lock"))
        );

        await Assert.That(after).IsEqualTo(before.Replace(Stale, HashOf("module m;\n# later\n")));
    }

    [Test]
    public async Task A_lock_that_is_up_to_date_is_not_written()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", "create module m;\n");

        directory.Put(
            "migrations.lock",
            $"goodb-migrations 1 naming=snake_case\none {HashOf("create module m;\n")} 1\n"
        );

        var result = Rewrite(directory);

        await Assert.That(result.Written).IsNull();
        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_new_file_that_says_a_length_of_one_number_is_ORM118_and_given_no_line()
    {
        const string Text =
            "create module m; create entity A { id: Int @primary; a: String @length(8); }\n";

        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", Text);
        directory.Put("migrations.lock", "goodb-migrations 1 naming=snake_case\n");

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM118");
        await Assert.That(result.Written).IsNull();
    }

    [Test]
    public async Task A_recorded_file_that_says_one_is_left_as_it_is()
    {
        const string Text =
            "create module m; create entity A { id: Int @primary; a: String @length(8); }\n";

        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", Text);

        directory.Put(
            "migrations.lock",
            $"goodb-migrations 1 naming=snake_case\none {HashOf(Text)} 1\n"
        );

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("goodb-migrations 1 naming=snake_case\nother STALE 1\n")]
    [Arguments("goodb-migrations 1 naming=snake_case\none STALE 1\nmore STALE 1\n")]
    public async Task A_lock_that_names_other_files_is_ORM234_and_left(string lines)
    {
        using var directory = new TemporaryDirectory();
        var text = lines.Replace("STALE", Stale);
        directory.Put("0001_one.goml", "create module m;\n");
        directory.Put("migrations.lock", text);

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM234");
        await Assert.That(directory.Text("migrations.lock")).IsEqualTo(text);
    }

    // Written by hand, with no 'create --empty' first.
    [Test]
    public async Task Files_after_those_of_the_lock_get_their_lines()
    {
        using var directory = new TemporaryDirectory();
        const string header = "goodb-migrations 1 naming=snake_case\n";
        directory.Put("0001_one.goml", "create module m;\n");
        directory.Put("0002_two.goml", "module m;\n");
        directory.Put("0003_three.goml", "module m;\n# later\n");
        directory.Put("migrations.lock", header + $"one {Stale} 1\n");

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(result.Added).IsEquivalentTo(["0002_two", "0003_three"]);

        await Assert
            .That(directory.Text("migrations.lock"))
            .IsEqualTo(
                header
                    + $"one {HashOf("create module m;\n")} 1\n"
                    + $"two {HashOf("module m;\n")} 1\n"
                    + $"three {HashOf("module m;\n# later\n")} 1\n"
            );
    }

    // Which of the two comes first is what a rebase settles.
    [Test]
    public async Task A_file_before_one_of_the_lock_is_ORM234_and_the_lock_is_left()
    {
        using var directory = new TemporaryDirectory();
        var text = $"goodb-migrations 1 naming=snake_case\ntwo {HashOf("module m;\n")} 1\n";
        directory.Put("0001_one.goml", "create module m;\n");
        directory.Put("0002_two.goml", "module m;\n");
        directory.Put("migrations.lock", text);

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM234");
        await Assert.That(directory.Text("migrations.lock")).IsEqualTo(text);
    }

    [Test]
    public async Task A_missing_lock_is_ORM234_and_none_is_made()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", "create module m;\n");

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM234");
        await Assert.That(directory.Names).IsEquivalentTo(["0001_one.goml"]);
    }

    [Test]
    public async Task A_line_of_a_newer_language_is_left()
    {
        using var directory = new TemporaryDirectory();
        var text = $"goodb-migrations 1 naming=snake_case\none {Stale} 2\n";
        directory.Put("0001_one.goml", "create module m;\n");
        directory.Put("migrations.lock", text);

        var result = Rewrite(directory);

        await Assert.That(result.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM248");
        await Assert.That(directory.Text("migrations.lock")).IsEqualTo(text);
    }

    // 095: a name that PostgreSQL would cut is refused unless the project is of SQLite alone.
    [Test]
    [Arguments("Every", "ORM370")]
    [Arguments("PostgreSql", "ORM370")]
    [Arguments("Sqlite", "")]
    public async Task A_limit_of_PostgreSQL_is_told_by_the_databases_of_the_project(
        string database,
        string expected
    )
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_one.goml", "create module m;\n");
        directory.Put("migrations.lock", $"goodb-migrations 1 naming=snake_case\none {Stale} 1\n");

        directory.Put(
            "0002_two.goml",
            $"module m;\ncreate function far(x: Int): Int = \"{new string('n', 64)}\";\n"
        );

        var result = new LockRefresh(
            new AuthoredDirectory(directory.Migrations),
            Enum.Parse<TargetDatabase>(database)
        ).Run();

        var said = string.Join(',', result.Diagnostics.Select(x => x.Descriptor.Id));

        await Assert.That(said).IsEqualTo(expected);
    }

    private static AuthoringResult Rewrite(TemporaryDirectory directory) =>
        new LockRefresh(new AuthoredDirectory(directory.Migrations)).Run();

    private static string HashOf(string text) => MigrationHash.Of(text).Value;
}
