using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Rebasing;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Tests.Authoring;

// 'goodb migration rebase' (specs/031, "Rebase"): the files and the lock of the other branch.
public class MigrationRebaseTests
{
    private const string Shop =
        "create module shop;\ncreate entity Customer { id: Int @primary; name: String; }\n";

    private const string Mobile = "module shop;\nalter entity Customer { add mobile: String?; }\n";

    private const string Nickname =
        "module shop;\nalter entity Customer { add nickname: String?; }\n";

    // Can only run after Nickname.
    private const string Alias =
        "module shop;\nalter entity Customer { rename nickname to alias; }\n";

    private static readonly string Header = "goodb-migrations 1 naming=snake_case\n";

    private static readonly string Theirs =
        Header + Line("create_shop", Shop) + Line("add_mobile", Mobile);

    [Test]
    public async Task Mine_go_after_the_others_and_the_lock_is_written()
    {
        using var directory = Met();

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsRefused).IsFalse();
        await Assert.That(result.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(result.Replayed).IsEqualTo(4);
        await Assert.That(result.IsLockWritten).IsTrue();

        await Assert
            .That(result.Renumbered.Select(x => $"{x.From.Label}>{x.To.Label}"))
            .IsEquivalentTo(["0002_add_nickname>0003_add_nickname", "0003_to_alias>0004_to_alias"]);

        await IsRebased(directory);
    }

    // 'migration lock' refuses it, and 'rebase' writes a line too.
    [Test]
    public async Task A_new_file_with_what_only_a_recorded_one_may_say_is_not_given_a_line()
    {
        using var directory = Met();

        directory.Put(
            "0004_add_code.goml",
            "module shop;\nalter entity Customer { add code: String? @length(8); }\n"
        );

        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM118"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_second_rebase_changes_no_file()
    {
        using var directory = Met();
        Rebase(directory).Onto(Other(Theirs));
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsUnchanged).IsTrue();
        await Assert.That(result.Replayed).IsEqualTo(4);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Without_migrations_of_mine_nothing_changes()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_create_shop.goml", Shop);
        directory.Put("0002_add_mobile.goml", Mobile);
        directory.Put("migrations.lock", Theirs.Replace("\n", "\r\n"));
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsUnchanged).IsTrue();
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Without_any_migration_no_lock_is_made()
    {
        using var directory = new TemporaryDirectory();

        var result = Rebase(directory).Onto(Other(Header));

        await Assert.That(result.IsUnchanged).IsTrue();
        await Assert.That(directory.Names.Length).IsEqualTo(0);
    }

    [Test]
    public async Task It_stops_between_any_two_steps_and_running_it_again_finishes()
    {
        var count = Changes(Met(), x => x.PlanOnto(Other(Theirs)));

        await Assert.That(count).IsEqualTo(3);

        for (var done = 0; done <= count; done++)
        {
            using var directory = Met();
            var rebase = Rebase(directory);

            foreach (var change in rebase.PlanOnto(Other(Theirs)).Changes.Take(done))
            {
                rebase.Make(change);
            }

            // No file is lost: each migration is there once.
            await Assert
                .That(
                    directory.Names.Count(x => x.EndsWith(".goml", System.StringComparison.Ordinal))
                )
                .IsEqualTo(4);

            var result = Rebase(directory).Onto(Other(Theirs));

            await Assert.That(result.IsRefused).IsFalse();
            await IsRebased(directory);
        }
    }

    // Each takes the number that the other had.
    [Test]
    public async Task Two_that_exchange_their_numbers_keep_their_texts()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_create_shop.goml", Shop);
        directory.Put("0002_add_nickname.goml", Nickname);
        directory.Put("0003_add_mobile.goml", Mobile);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsRefused).IsFalse();
        await Assert.That(directory.Text("0002_add_mobile.goml")).IsEqualTo(Mobile);
        await Assert.That(directory.Text("0003_add_nickname.goml")).IsEqualTo(Nickname);
        await Assert.That(directory.Names.Length).IsEqualTo(4);
    }

    [Test]
    public async Task A_replay_that_fails_names_both_files_and_changes_nothing()
    {
        using var directory = Met();
        directory.Put("0002_add_nickname.goml", Mobile);
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        var refused = result.Diagnostics.Single();
        await Assert.That(refused.Descriptor.Id).IsEqualTo("ORM236");
        await Assert.That(refused.Location!.FilePath).EndsWith("0002_add_nickname.goml");
        await Assert.That(refused.Location!.LineSpan.Start.Line).IsEqualTo(1);
        await Assert.That(refused.Message).Contains("0002_add_mobile");
        await Assert.That(refused.Message).Contains("line 2");
        await Assert.That(result.Refusal).Contains("Nothing was changed");
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_todo_does_not_stop_a_rebase()
    {
        using var directory = Met();
        directory.Put("0003_to_alias.goml", Alias + "todo;\n");

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsRefused).IsFalse();
        await Assert.That(directory.Names).Contains("0004_to_alias.goml");
    }

    [Test]
    public async Task One_name_in_two_files_is_ORM233()
    {
        using var directory = Met();
        directory.Put("0003_add_mobile.goml", Nickname);
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM233"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_file_of_the_other_lock_that_is_not_here_says_to_merge_first()
    {
        using var directory = Met();
        File.Delete(Path.Combine(directory.Migrations, "0002_add_mobile.goml"));
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.Refusal).Contains("add_mobile");
        await Assert.That(result.Refusal).Contains("Merge");
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_stale_hash_of_theirs_is_said_and_the_line_stays_as_they_have_it()
    {
        using var directory = Met();
        directory.Put("0002_add_mobile.goml", Mobile + "# edited\n");

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM235"]);
        await Assert.That(directory.Text("0002_add_mobile.goml")).IsEqualTo(Mobile + "# edited\n");
        await Assert.That(directory.Text("migrations.lock")).StartsWith(Theirs);
    }

    // As 'goodb migration lock' leaves a file that was edited before anyone applied it.
    [Test]
    public async Task A_hash_of_theirs_that_was_rewritten_here_is_no_reason_to_write()
    {
        using var directory = new TemporaryDirectory();
        directory.Put("0001_create_shop.goml", Shop);
        directory.Put("0002_add_mobile.goml", Mobile + "# edited\n");

        directory.Put(
            "migrations.lock",
            Header + Line("create_shop", Shop) + Line("add_mobile", Mobile + "# edited\n")
        );

        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsUnchanged).IsTrue();
        await Assert.That(Ids(result)).IsEquivalentTo(["ORM235"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_hash_of_theirs_that_was_rewritten_here_stays_when_the_lock_is_written()
    {
        using var directory = Met();
        directory.Put("0002_add_mobile.goml", Mobile + "# edited\n");
        var rewritten = Line("add_mobile", Mobile + "# edited\n");

        directory.Put(
            "migrations.lock",
            Header + Line("create_shop", Shop) + rewritten + Line("add_nickname", Nickname)
        );

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.IsLockWritten).IsTrue();
        await Assert.That(directory.Text("migrations.lock")).Contains(rewritten);
        await Assert.That(Ids(result)).IsEquivalentTo(["ORM235"]);
    }

    [Test]
    public async Task A_line_of_mine_without_a_file_is_told_as_it_goes()
    {
        using var directory = Met();
        directory.Put("migrations.lock", directory.Text("migrations.lock") + Line("add_fax", ""));

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(result.Dropped.Select(x => x.Value)).IsEquivalentTo(["add_fax"]);
        await IsRebased(directory);
    }

    [Test]
    public async Task A_header_of_mine_of_a_newer_lock_is_ORM248()
    {
        using var directory = Met();
        directory.Put("migrations.lock", "goodb-migrations 2 naming=snake_case\n");

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM248"]);
    }

    [Test]
    [Arguments("goodb-migrations 1 naming=verbatim\n")]
    [Arguments(
        "<<<<<<< HEAD\ngoodb-migrations 1 naming=snake_case\n=======\n"
            + "goodb-migrations 1 naming=verbatim\n>>>>>>> main\n"
    )]
    public async Task A_header_of_mine_that_differs_is_ORM234(string mine)
    {
        using var directory = Met();
        directory.Put("migrations.lock", mine);
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    // Written again from the other lines, the lock would lose the order that this one gives.
    [Test]
    public async Task A_line_of_mine_that_cannot_be_read_is_told_and_changes_nothing()
    {
        using var directory = Met();

        directory.Put(
            "migrations.lock",
            Header
                + "<<<<<<< HEAD\n"
                + Line("add_nickname", Nickname).Replace(" 1\n", " 1 \n")
                + "=======\n>>>>>>> main\n"
        );

        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
        await Assert.That(result.Diagnostics.Single().Location!.LineSpan.Start.Line).IsEqualTo(2);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_line_of_mine_of_a_newer_language_is_ORM248()
    {
        using var directory = Met();
        directory.Put("migrations.lock", Header + Line("add_nickname", Nickname, version: 2));
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM248"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    [Arguments("nonsense\n", "ORM234")]
    [Arguments("<<<<<<< HEAD\n", "ORM234")]
    [Arguments("goodb-migrations 2 naming=snake_case\n", "ORM248")]
    public async Task An_other_lock_that_cannot_be_read_is_told(string other, string id)
    {
        using var directory = Met();
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(other));

        await Assert.That(Ids(result)).IsEquivalentTo([id]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_file_without_the_name_of_a_migration_is_ORM234()
    {
        using var directory = Met();
        directory.Put("notes.goml", "");

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
    }

    // As 'git rebase' leaves it when the branch has a second commit with a migration: their order is not in the files.
    [Test]
    public async Task Two_of_mine_with_one_number_are_not_put_in_an_order_by_guess()
    {
        using var directory = Met();
        directory.Put("0002_to_alias.goml", Alias);
        File.Delete(Path.Combine(directory.Migrations, "0003_to_alias.goml"));
        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM231"]);
        await Assert.That(result.Refusal).Contains("Rename");
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    // The side of the other branch comes first in the lock that 'git rebase' leaves.
    [Test]
    public async Task A_rewritten_hash_is_found_on_either_side_of_a_conflict()
    {
        using var directory = Met();
        directory.Put("0002_add_mobile.goml", Mobile + "# edited\n");
        var rewritten = Line("add_mobile", Mobile + "# edited\n");

        directory.Put(
            "migrations.lock",
            Header
                + Line("create_shop", Shop)
                + "<<<<<<< HEAD\n"
                + Line("add_mobile", Mobile)
                + "=======\n"
                + rewritten
                + Line("add_nickname", Nickname)
                + ">>>>>>> davi\n"
        );

        Rebase(directory).Onto(Other(Theirs));

        await Assert.That(directory.Text("migrations.lock")).Contains(rewritten);
    }

    [Test]
    public async Task An_order_that_the_lock_has_the_other_way_round_is_ORM234()
    {
        using var directory = Met();

        directory.Put(
            "migrations.lock",
            Header + Line("to_alias", Alias) + Line("add_nickname", Nickname)
        );

        var before = Snapshot(directory);

        var result = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task A_stale_hash_is_said_of_the_name_that_the_file_takes()
    {
        using var directory = Rebased();
        directory.Put("0004_to_alias.goml", Alias + "# edited\n");

        var result = Rebase(directory).Move(Named("add_mobile"));

        var stale = result.Diagnostics.Single();
        await Assert.That(stale.Message).Contains("0003_to_alias");
        await Assert.That(stale.Location!.FilePath).EndsWith("0003_to_alias.goml");
    }

    [Test]
    public async Task Move_among_others_that_share_a_number_is_ORM231()
    {
        using var directory = Met();
        var before = Snapshot(directory);

        var result = Rebase(directory).Move(Named("to_alias"));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM231"]);
        await Assert.That(result.Refusal).Contains("Rename");
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Move_with_a_line_that_cannot_be_read_is_ORM234()
    {
        using var directory = Met();
        directory.Put("migrations.lock", directory.Text("migrations.lock") + "add_fax nothing 1\n");
        var before = Snapshot(directory);

        var result = Rebase(directory).Move(Named("add_mobile"));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Move_puts_the_named_migration_last()
    {
        using var directory = Met();

        var result = Rebase(directory).Move(Named("add_mobile"));

        await Assert.That(result.IsRefused).IsFalse();
        await Assert.That(result.Replayed).IsEqualTo(4);

        await Assert
            .That(directory.Names)
            .IsEquivalentTo([
                "0001_create_shop.goml",
                "0002_add_nickname.goml",
                "0003_to_alias.goml",
                "0004_add_mobile.goml",
                "migrations.lock",
            ]);

        await Assert
            .That(directory.Text("migrations.lock"))
            .IsEqualTo(
                Header
                    + Line("create_shop", Shop)
                    + Line("add_nickname", Nickname)
                    + Line("to_alias", Alias)
                    + Line("add_mobile", Mobile)
            );

        await Assert.That(Rebase(directory).Move(Named("add_mobile")).IsUnchanged).IsTrue();
    }

    [Test]
    public async Task Move_stops_between_any_two_steps_and_running_it_again_finishes()
    {
        var count = Changes(Rebased(), x => x.PlanMove(Named("add_mobile")));

        await Assert.That(count).IsEqualTo(4);

        for (var done = 0; done <= count; done++)
        {
            using var directory = Rebased();
            var rebase = Rebase(directory);

            foreach (var change in rebase.PlanMove(Named("add_mobile")).Changes.Take(done))
            {
                rebase.Make(change);
            }

            var result = Rebase(directory).Move(Named("add_mobile"));

            await Assert.That(result.IsRefused).IsFalse();
            await Assert.That(directory.Text("0002_add_nickname.goml")).IsEqualTo(Nickname);
            await Assert.That(directory.Text("0003_to_alias.goml")).IsEqualTo(Alias);
            await Assert.That(directory.Text("0004_add_mobile.goml")).IsEqualTo(Mobile);
            await Assert.That(directory.Names.Length).IsEqualTo(5);
        }
    }

    // The line of one that stays keeps its hash, so that a change to it is still told.
    [Test]
    public async Task Move_does_not_rewrite_the_hash_of_one_that_stays()
    {
        using var directory = Met();
        directory.Put("0001_create_shop.goml", Shop + "# edited\n");

        var result = Rebase(directory).Move(Named("add_mobile"));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM235"]);
        await Assert.That(directory.Text("migrations.lock")).Contains(Line("create_shop", Shop));
    }

    [Test]
    public async Task Move_of_a_name_that_no_file_has_is_refused()
    {
        using var directory = Met();
        var before = Snapshot(directory);

        var result = Rebase(directory).Move(Named("add_fax"));

        await Assert.That(result.Refusal).Contains("add_fax");
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Move_with_a_line_that_no_file_has_is_ORM234()
    {
        using var directory = Met();
        directory.Put("migrations.lock", directory.Text("migrations.lock") + Line("add_fax", ""));
        var before = Snapshot(directory);

        var result = Rebase(directory).Move(Named("add_mobile"));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
        await Assert.That(Snapshot(directory)).IsEquivalentTo(before);
    }

    [Test]
    public async Task Move_without_a_lock_is_ORM234()
    {
        using var directory = Met();
        File.Delete(Path.Combine(directory.Migrations, "migrations.lock"));

        var result = Rebase(directory).Move(Named("add_mobile"));

        await Assert.That(Ids(result)).IsEquivalentTo(["ORM234"]);
    }

    [Test]
    public async Task What_is_wrong_with_the_lock_of_the_other_branch_names_where_it_is_from()
    {
        using var directory = Met();

        var result = Rebase(directory).Onto(Other(Header + "not a line\n"));

        await Assert
            .That(result.Diagnostics.Single().Location!.FilePath)
            .IsEqualTo("main:migrations/migrations.lock");
    }

    // A directory where the lock is written beside its place stands for a disk that fails after the renames.
    [Test]
    public async Task A_write_that_fails_half_way_says_what_was_renamed_and_a_second_run_finishes()
    {
        using var directory = Met();
        var obstacle = Path.Combine(directory.Migrations, "migrations.lock.writing");
        Directory.CreateDirectory(obstacle);

        var interrupted = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(interrupted.IsRefused).IsTrue();
        await Assert.That(interrupted.Interruption).IsNotNull();

        await Assert
            .That(interrupted.Renumbered.Select(x => $"{x.From.Label}>{x.To.Label}"))
            .IsEquivalentTo(["0002_add_nickname>0003_add_nickname", "0003_to_alias>0004_to_alias"]);

        Directory.Delete(obstacle);
        var finished = Rebase(directory).Onto(Other(Theirs));

        await Assert.That(finished.IsRefused).IsFalse();
        await IsRebased(directory);
    }

    [Test]
    public async Task The_mark_and_the_line_ends_of_the_lock_stay()
    {
        using var directory = Met();

        File.WriteAllBytes(
            Path.Combine(directory.Migrations, "migrations.lock"),
            Encoding.UTF8.GetBytes("\uFEFF" + Header.Replace("\n", "\r\n"))
        );

        Rebase(directory).Onto(Other(Theirs));

        var written = Encoding.UTF8.GetString(
            File.ReadAllBytes(Path.Combine(directory.Migrations, "migrations.lock"))
        );

        await Assert.That(written).StartsWith("\uFEFFgoodb-migrations");
        await Assert.That(written.Replace("\r\n", "")).DoesNotContain("\n");
    }

    // As a merge of two branches leaves it: theirs added a mobile, mine a nickname and then renamed it.
    private static TemporaryDirectory Met()
    {
        var directory = new TemporaryDirectory();
        directory.Put("0001_create_shop.goml", Shop);
        directory.Put("0002_add_mobile.goml", Mobile);
        directory.Put("0002_add_nickname.goml", Nickname);
        directory.Put("0003_to_alias.goml", Alias);

        directory.Put(
            "migrations.lock",
            Header
                + Line("create_shop", Shop)
                + "<<<<<<< HEAD\n"
                + Line("add_nickname", Nickname)
                + Line("to_alias", Alias)
                + "=======\n"
                + Line("add_mobile", Mobile)
                + ">>>>>>> main\n"
        );

        return directory;
    }

    private static int Changes(
        TemporaryDirectory directory,
        System.Func<MigrationRebase, RebasePlan> plan
    )
    {
        using (directory)
        {
            return plan(Rebase(directory)).Changes.Count;
        }
    }

    private static TemporaryDirectory Rebased()
    {
        var directory = Met();
        Rebase(directory).Onto(Other(Theirs));

        return directory;
    }

    private static async Task IsRebased(TemporaryDirectory directory)
    {
        await Assert
            .That(directory.Names)
            .IsEquivalentTo([
                "0001_create_shop.goml",
                "0002_add_mobile.goml",
                "0003_add_nickname.goml",
                "0004_to_alias.goml",
                "migrations.lock",
            ]);

        await Assert.That(directory.Text("0003_add_nickname.goml")).IsEqualTo(Nickname);
        await Assert.That(directory.Text("0004_to_alias.goml")).IsEqualTo(Alias);

        await Assert
            .That(directory.Text("migrations.lock"))
            .IsEqualTo(Theirs + Line("add_nickname", Nickname) + Line("to_alias", Alias));
    }

    private static List<string> Snapshot(TemporaryDirectory directory) =>
        [
            .. directory.Names.Select(x =>
                x
                + ":"
                + System.Convert.ToHexString(
                    File.ReadAllBytes(Path.Combine(directory.Migrations, x))
                )
            ),
        ];

    private static BranchLock Other(string text) =>
        BranchLock.Of(text, "main:migrations/migrations.lock");

    private static IEnumerable<string> Ids(RebaseResult result) =>
        result.Diagnostics.Select(x => x.Descriptor.Id);

    private static MigrationName Named(string name) => MigrationName.From(name)!.Value;

    private static MigrationRebase Rebase(TemporaryDirectory directory) =>
        new(new AuthoredDirectory(directory.Migrations));

    private static string Line(string name, string text, int version = 1) =>
        $"{name} {MigrationHash.Of(text).Value} {version}\n";
}
