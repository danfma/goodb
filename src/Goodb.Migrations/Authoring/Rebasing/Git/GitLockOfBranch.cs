using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring.Rebasing.Git;

/// <summary>
/// The lock that a branch of the repository of a directory of migrations has for it, read with <c>git show</c>. It does
/// not fetch: a branch of a remote is as it was fetched last.
/// </summary>
internal sealed class GitLockOfBranch : ILockOfBranch
{
    private const string DefaultOfOrigin = "refs/remotes/origin/HEAD";

    private readonly string _directory;
    private readonly string _git;

    /// <param name="directory">The directory of the migrations, which has to be there.</param>
    /// <param name="git">The program that is run.</param>
    public GitLockOfBranch(string directory, string git = "git")
    {
        _directory = directory;
        _git = git;
    }

    public BranchLock Read(BranchName? branch)
    {
        try
        {
            return ReadFromRepository(branch);
        }
        catch (Win32Exception e)
        {
            return BranchLock.Missing(
                $"Git could not be run: {e.Message} Without Git, use 'rebase --move <name>'."
            );
        }
    }

    private BranchLock ReadFromRepository(BranchName? branch)
    {
        // Where the directory is in its repository, which need not be at the root of it.
        var prefix = Run("rev-parse", "--show-prefix");

        if (prefix.ExitCode != 0)
        {
            return BranchLock.Missing(
                $"'{_directory}' is not in a Git repository ({prefix.Error.Trim()}). Without Git, use "
                    + "'rebase --move <name>'."
            );
        }

        if ((branch ?? DefaultBranch()) is not { } name)
        {
            return BranchLock.Missing(
                "The default branch of 'origin' is not known here. Name the branch with '--onto', or run "
                    + "'git remote set-head origin --auto'."
            );
        }

        var commit = Run("rev-parse", "--verify", "--quiet", name.Value + "^{commit}");

        if (commit.ExitCode != 0)
        {
            return BranchLock.Missing($"There is no branch or commit '{name}' in this repository.");
        }

        var path = prefix.Output.TrimEnd('\r', '\n') + MigrationLock.FileName;
        var shown = Run("show", $"{commit.Output.Trim()}:{path}");

        return shown.ExitCode == 0
            ? BranchLock.Of(shown.Output)
            : BranchLock.Missing(
                $"'{name}' has no {path}, so it has no migrations to come after ({shown.Error.Trim()})."
            );
    }

    private BranchName? DefaultBranch()
    {
        var head = Run("symbolic-ref", "--quiet", "--short", DefaultOfOrigin);

        return head.ExitCode == 0 ? BranchName.From(head.Output.Trim()) : null;
    }

    private GitRun Run(params string[] arguments)
    {
        var start = new ProcessStartInfo(_git, ["-C", _directory, .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        // A hook of Git runs with these, and they would name another repository than the one of the directory.
        start.Environment.Remove("GIT_DIR");
        start.Environment.Remove("GIT_WORK_TREE");

        // A partial clone would fetch what it lacks, and ask for a password that nobody is there to give.
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = new Process { StartInfo = start };
        var error = new StringBuilder();
        process.ErrorDataReceived += (_, x) => error.AppendLine(x.Data);
        process.Start();

        // Both are drained at once, or a program that fills the one that waits does not end.
        process.BeginErrorReadLine();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        return new GitRun(process.ExitCode, output, error.ToString());
    }

    private readonly record struct GitRun(int ExitCode, string Output, string Error);
}
