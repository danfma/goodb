using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Rebasing;
using Goodb.Migrations.Authoring.Rebasing.Git;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

// Story 3 of specs/031, "Two branches that meet", on real Git repositories.
public class RebaseOverGitTests
{
    private const string Base = "module shop; entity Customer { id: Int @primary; name: String; }";

    [Test]
    [Arguments("")]
    [Arguments("back end/Shop.Api")]
    public async Task Two_branches_meet_by_a_merge(string project)
    {
        using var repository = Branches(project, Adding("mobile"), Adding("nickname"));

        repository.Fails("merge", "-q", "--no-edit", "main");
        await Assert.That(repository.Lock).Contains("<<<<<<<");

        await MeetsAfterRebase(repository);
    }

    [Test]
    [Arguments("")]
    [Arguments("back end/Shop.Api")]
    public async Task Two_branches_meet_by_a_rebase_of_Git(string project)
    {
        using var repository = Branches(project, Adding("mobile"), Adding("nickname"));

        repository.Fails("rebase", "main");
        await Assert.That(repository.Lock).Contains("<<<<<<<");

        await MeetsAfterRebase(repository);
    }

    // The second commit brings a number that is below the one its first migration has by then. No two tie.
    [Test]
    public async Task A_second_commit_of_a_rebase_of_Git_does_not_swap_mine()
    {
        using var repository = new GitRepository("");
        repository.Create(Base, "create_shop");
        repository.Commit("shop");
        repository.Run("switch", "-q", "-c", "davi");
        repository.Create(Adding("nickname"), "davi_one");
        repository.Commit("davi one");
        repository.Create(With("nickname", "fax"), "davi_two");
        repository.Commit("davi two");
        repository.Run("switch", "-q", "main");
        repository.Create(Adding("mobile"), "carla_one");
        repository.Commit("carla one");
        repository.Create(With("mobile", "phone"), "carla_two");
        repository.Commit("carla two");
        repository.Run("switch", "-q", "davi");
        repository.Fails("rebase", "main");
        var first = repository.Rebase("main");
        repository.Run("add", "-A");

        // The lock may or may not be in a conflict at the second commit.
        repository.TryRun("-c", "core.editor=true", "rebase", "--continue");
        var before = repository.Snapshot();

        var second = repository.Rebase("main");

        await Assert.That(first.IsRefused).IsFalse();
        await Assert.That(second.Diagnostics.Single().Descriptor.Id).IsEqualTo("ORM234");
        await Assert
            .That(second.Diagnostics.Single().Message)
            .Contains("'davi_one' before 'davi_two'");
        await Assert.That(repository.Snapshot()).IsEquivalentTo(before);
    }

    [Test]
    [Arguments("merge")]
    [Arguments("rebase")]
    public async Task Both_add_phone_and_nothing_is_changed(string command)
    {
        using var repository = Branches("", Adding("phone"), Adding("phone"));

        repository.Fails(command, "main");
        var before = repository.Snapshot();

        var result = repository.Rebase("main");

        var refused = result.Diagnostics.Single();
        await Assert.That(refused.Descriptor.Id).IsEqualTo("ORM236");
        await Assert.That(refused.Location!.FilePath).EndsWith("0002_davi.goml");
        await Assert.That(refused.Message).Contains("0002_carla");
        await Assert.That(repository.Snapshot()).IsEquivalentTo(before);
    }

    [Test]
    public async Task Without_a_branch_it_is_the_default_one_of_origin()
    {
        using var repository = Branches("", Adding("mobile"), Adding("nickname"));
        repository.Run("update-ref", "refs/remotes/origin/trunk", "main");
        repository.Run("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/trunk");
        repository.Fails("merge", "-q", "main");

        var result = repository.RebaseOntoDefault();

        await Assert.That(result.IsRefused).IsFalse();
        await Assert.That(result.Renumbered.Single().To.Label).IsEqualTo("0003_davi");
    }

    [Test]
    public async Task Each_way_of_having_no_lock_to_read_has_its_message()
    {
        using var repository = new GitRepository("");
        repository.Commit("empty");
        repository.Run("branch", "without");
        repository.Write("0001_one.goml", "create module m;\n");

        await Assert.That(Problem(repository, "nowhere")).Contains("no branch or commit 'nowhere'");
        await Assert.That(Problem(repository, "without")).Contains("has no");
        await Assert.That(Problem(repository, "without")).Contains("fatal:");

        var unknown = await new GitLockOfBranch(repository.Migrations).ReadDefaultAsync(default);
        await Assert.That(unknown.Problem).Contains("default branch");

        var absent = await new GitLockOfBranch(repository.Migrations, "no-such-git").ReadAsync(
            Named("main"),
            default
        );

        await Assert.That(absent.Problem).Contains("Git could not be run");

        using var plain = new TemporaryDirectory();
        plain.Put("0001_one.goml", "create module m;\n");
        var outside = await new GitLockOfBranch(plain.Migrations).ReadAsync(Named("main"), default);
        await Assert.That(outside.Problem).Contains("not in a Git repository");
    }

    [Test]
    public async Task A_lock_read_from_a_branch_says_where_it_is_from()
    {
        using var repository = Branches("app", Adding("mobile"), Adding("nickname"));

        var read = await new GitLockOfBranch(repository.Migrations).ReadAsync(
            Named("main"),
            default
        );

        await Assert.That(read.Origin).IsEqualTo("main:app/migrations/migrations.lock");
    }

    [Test]
    public async Task Reading_the_lock_of_a_branch_can_be_cancelled()
    {
        using var repository = Branches("", Adding("mobile"), Adding("nickname"));
        var git = new GitLockOfBranch(repository.Migrations);

        await Assert
            .That(async () => await git.ReadAsync(Named("main"), new CancellationToken(true)))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task A_problem_of_Git_is_the_refusal_of_the_rebase()
    {
        using var repository = new GitRepository("");
        repository.Commit("empty");
        repository.Write("0001_one.goml", "create module m;\n");

        var result = repository.Rebase("nowhere");

        await Assert.That(result.Refusal).Contains("nowhere");
    }

    [Test]
    [Arguments("--output=x")]
    [Arguments("")]
    public async Task What_Git_would_read_as_an_option_is_no_branch(string text)
    {
        await Assert.That(BranchName.From(text)).IsNull();
    }

    // A hook runs with the repository that it is of in its environment.
    [Test]
    [NotInParallel]
    public async Task The_repository_is_the_one_of_the_directory_whatever_the_environment_says()
    {
        using var other = new GitRepository("");
        using var repository = Branches("app", Adding("mobile"), Adding("nickname"));
        repository.Fails("merge", "-q", "main");
        Environment.SetEnvironmentVariable("GIT_DIR", other.Objects);

        try
        {
            await Assert.That(repository.Rebase("main").IsRefused).IsFalse();
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_DIR", null);
        }
    }

    private static BranchName Named(string branch) => BranchName.From(branch)!.Value;

    private static string? Problem(GitRepository repository, string branch) =>
        new GitLockOfBranch(repository.Migrations)
            .ReadAsync(Named(branch), CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult()
            .Problem;

    private static async Task MeetsAfterRebase(GitRepository repository)
    {
        var result = repository.Rebase("main");

        await Assert.That(result.IsRefused).IsFalse();
        await Assert.That(result.Replayed).IsEqualTo(3);

        await Assert
            .That(result.Renumbered.Select(x => $"{x.From.Label}>{x.To.Label}"))
            .IsEquivalentTo(["0002_davi>0003_davi"]);

        var created = repository.Create(
            "module shop; entity Customer { id: Int @primary; name: String; "
                + "mobile: String?; nickname: String?; }",
            "nothing"
        );

        await Assert.That(created.Diagnostics.Count).IsEqualTo(0);
        await Assert.That(created.Written).IsNull();
    }

    private static string With(string first, string second) =>
        Base.Replace("name: String;", $"name: String; {first}: String?; {second}: String?;");

    private static string Adding(string member) =>
        Base.Replace("name: String;", $"name: String; {member}: String?;");

    // 'main' with what Carla created, and Davi's branch, checked out, with what Davi did.
    private static GitRepository Branches(string project, string carla, string davi)
    {
        var repository = new GitRepository(project);
        repository.Create(Base, "create_shop");
        repository.Commit("shop");
        repository.Run("switch", "-q", "-c", "davi");
        repository.Create(davi, "davi");
        repository.Commit("davi");
        repository.Run("switch", "-q", "main");
        repository.Create(carla, "carla");
        repository.Commit("carla");
        repository.Run("switch", "-q", "davi");

        return repository;
    }

    private sealed class GitRepository : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(),
            "goodb_rebase_" + Guid.NewGuid().ToString("N")
        );

        public GitRepository(string project)
        {
            Migrations = Path.Combine(_root, project, "migrations");
            Directory.CreateDirectory(_root);
            Run("init", "-q", "-b", "main");
            Run("config", "user.name", "Test");
            Run("config", "user.email", "test@example.invalid");
            Run("config", "commit.gpgsign", "false");
            Run("config", "core.autocrlf", "false");
            Run("config", "core.hooksPath", "no-hooks");
        }

        public string Migrations { get; }

        public string Objects => Path.Combine(_root, ".git");

        public string Lock => File.ReadAllText(Path.Combine(Migrations, "migrations.lock"));

        public AuthoringResult Create(string schema, string name)
        {
            var result = new MigrationAuthor(new AuthoredDirectory(Migrations)).Create(
                new MigrationRequest(Sources(schema), name)
            );

            return result.HasErrors
                ? throw new InvalidOperationException(result.Diagnostics[0].Message)
                : result;
        }

        public RebaseResult Rebase(string branch) => RebaseOnto(Named(branch));

        public RebaseResult RebaseOntoDefault() => RebaseOnto(null);

        private RebaseResult RebaseOnto(BranchName? branch) =>
            new MigrationRebase(new AuthoredDirectory(Migrations))
                .OntoAsync(new GitLockOfBranch(Migrations), branch, CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();

        public void Write(string name, string text)
        {
            Directory.CreateDirectory(Migrations);
            File.WriteAllText(Path.Combine(Migrations, name), text);
        }

        public List<string> Snapshot() =>
            [
                .. Directory
                    .EnumerateFiles(Migrations)
                    .Order(StringComparer.Ordinal)
                    .Select(x => x + ":" + Convert.ToHexString(File.ReadAllBytes(x))),
            ];

        public void Commit(string message)
        {
            Run("add", "-A");
            Run("commit", "-q", "--allow-empty", "-m", message);
        }

        public void Run(params string[] arguments)
        {
            var (code, error) = Git(arguments);

            if (code != 0)
            {
                throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error}");
            }
        }

        public void TryRun(params string[] arguments) => Git(arguments);

        // A conflict is an exit code that is not 0.
        public void Fails(params string[] arguments)
        {
            if (Git(arguments).Code == 0)
            {
                throw new InvalidOperationException(
                    $"git {string.Join(' ', arguments)} succeeded."
                );
            }
        }

        public void Dispose()
        {
            // The objects of a repository are read-only, which Windows does not delete.
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }

        private (int Code, string Error) Git(string[] arguments)
        {
            var start = new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = _root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            // GIT_EDITOR in the caller's environment overrides -c core.editor=true.
            start.Environment.Remove("GIT_EDITOR");

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            return (process.ExitCode, error + output.Result);
        }
    }
}
