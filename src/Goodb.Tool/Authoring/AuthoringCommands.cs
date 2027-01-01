using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Rebasing;
using Goodb.Migrations.Authoring.Rebasing.Git;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.Tool.CommandLine;
using Goodb.Tool.CompiledSchema;
using Goodb.Tool.Folders;
using Goodb.Tool.Presentation;
using Goodb.Tool.Projects;

namespace Goodb.Tool.Authoring;

/// <summary>The commands that write the files of the migrations: <c>create</c>, <c>rebase</c> and <c>lock</c>.</summary>
internal static class AuthoringCommands
{
    private const string LimitsAreTold = "the limits of PostgreSQL are told";

    /// <summary>Write the next migration with what changed in the schema of the project.</summary>
    /// <param name="name">-n, The name of the migration, of a-z, 0-9 and '_'.</param>
    /// <param name="empty">Write a file to be filled by hand.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="project">A .csproj or its folder (default: the one project of the current folder).</param>
    /// <param name="noBuild">Read the assembly that is there instead of building the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> CreateAsync(
        string? name = null,
        bool empty = false,
        string? migrationsDir = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null,
        CancellationToken cancellationToken = default
    )
    {
        ProblemPresenter.CommandsCarry(new GivenOptions(null, migrationsDir));
        var request = new ProjectRequest(project, noBuild, configuration, framework);

        var built = await ProjectBuild.OfAsync(request, Console.Out, cancellationToken);
        var sources = ProjectSchema.Read(built);

        var folder = MigrationsFolder.At(migrationsDir);
        folder.WarnOfEarlierMigrations();
        var author = new MigrationAuthor(folder.ForWriting());
        cancellationToken.ThrowIfCancellationRequested();

        var result = author.Create(
            new MigrationRequest(sources, name, empty) { Target = built.Database }
        );

        ProblemPresenter.Show(result.Diagnostics);

        return result.HasErrors ? 1 : Tell(result);
    }

    /// <summary>Number the migrations of this branch after those of another.</summary>
    /// <param name="onto">The branch or commit to come after (default: the default branch of origin).</param>
    /// <param name="move">Without Git: the name of the migration to put after all the others.</param>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="project">A .csproj or its folder, which says its databases (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Accepted as by the commands that build: this one never builds the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> RebaseAsync(
        string? onto = null,
        string? move = null,
        string? migrationsDir = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null,
        CancellationToken cancellationToken = default
    )
    {
        ProblemPresenter.CommandsCarry(new GivenOptions(null, migrationsDir));

        if (onto is not null && move is not null)
        {
            throw new CommandFailedException("Give --onto or --move, not both.");
        }

        var folder = MigrationsFolder.At(migrationsDir).RequireExisting();

        var declared = await DeclaredDatabases.AtHandAsync(
            new ProjectRequest(project, noBuild, configuration, framework),
            LimitsAreTold,
            cancellationToken
        );

        var rebase = new MigrationRebase(
            folder.ForWriting(),
            isForSqlite: declared is TargetDatabase.Sqlite
        );

        var result = move is null
            ? await rebase.OntoAsync(
                new GitLockOfBranch(folder.Path),
                BranchOf(onto),
                cancellationToken
            )
            : rebase.Move(NameOf(move));

        ProblemPresenter.Show(result.Diagnostics);

        return Tell(result);
    }

    /// <summary>Rewrite the hashes of the lock that are stale, and add the migrations after its last one.</summary>
    /// <param name="migrationsDir">Folder of the migrations, relative to the current folder (default: migrations).</param>
    /// <param name="project">A .csproj or its folder, which says its databases (default: the one project of the current folder, if any).</param>
    /// <param name="noBuild">Accepted as by the commands that build: this one never builds the project.</param>
    /// <param name="configuration">Build configuration of the project.</param>
    /// <param name="framework">Target framework, for a project that has several.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<int> LockAsync(
        string? migrationsDir = null,
        string? project = null,
        bool noBuild = false,
        string? configuration = null,
        string? framework = null,
        CancellationToken cancellationToken = default
    )
    {
        ProblemPresenter.CommandsCarry(new GivenOptions(null, migrationsDir));
        var folder = MigrationsFolder.At(migrationsDir).RequireExisting();

        var declared = await DeclaredDatabases.AtHandAsync(
            new ProjectRequest(project, noBuild, configuration, framework),
            LimitsAreTold,
            cancellationToken
        );

        var result = new LockRefresh(folder.ForWriting(), declared ?? TargetDatabase.Every).Run();

        ProblemPresenter.Show(result.Diagnostics);

        if (result.HasErrors)
        {
            return 1;
        }

        foreach (var name in result.Added)
        {
            Console.WriteLine($"Added {name} to the lock.");
        }

        Console.WriteLine(
            result.Written is null
                ? "The hashes of the lock are those of the files."
                : $"Wrote the hashes of the files into {result.Written}."
        );

        return 0;
    }

    private static int Tell(AuthoringResult result)
    {
        var unwritten = string.Join(", ", result.Unwritten);

        if (result.Written is null)
        {
            if (result.Unwritten.Count > 0)
            {
                throw new CommandFailedException(
                    $"No migration was created: what changed in {unwritten} cannot be written."
                );
            }

            Console.WriteLine("No schema changes.");

            return 0;
        }

        Console.WriteLine($"Created {Path.GetFullPath(result.Written)}");
        ProblemPresenter.Show(result.Undecided);

        if (result.Unwritten.Count > 0)
        {
            Console.WriteLine($"Left for a later 'create', as the file says: {unwritten}.");
        }

        return 0;
    }

    private static int Tell(RebaseResult result)
    {
        if (result.Interruption is { } interruption)
        {
            throw new CommandFailedException(Interrupted(result, interruption));
        }

        if (result.IsRefused)
        {
            throw new CommandFailedException(
                string.Join('\n', new[] { result.Refusal, "Nothing was changed." }.OfType<string>())
            );
        }

        if (result.IsUnchanged)
        {
            Console.WriteLine("There is nothing to rebase.");

            return 0;
        }

        foreach (var (from, to) in result.Renumbered)
        {
            Console.WriteLine($"{from.Label} is now {to.Label}.");
        }

        foreach (var name in result.Dropped)
        {
            Console.WriteLine($"The lock no longer lists '{name}', which no file has.");
        }

        var written = result.IsLockWritten ? "migrations.lock was written again. " : string.Empty;

        Console.WriteLine(
            ProblemPresenter.Said(
                $"{written}{result.Replayed} migrations replay. Run 'goodb migration status' to compare them with "
                    + "the schema."
            )
        );

        return 0;
    }

    private static string Interrupted(RebaseResult result, string interruption)
    {
        var renamed =
            result.Renumbered.Count == 0
                ? "No file was renamed."
                : "Renamed so far: "
                    + string.Join(
                        ", ",
                        result.Renumbered.Select(x => $"{x.From.Label} to {x.To.Label}")
                    )
                    + ".";

        return $"The rebase stopped half way: {interruption}\n{renamed}\n"
            + "Run the same 'goodb migration rebase' again, which finishes it.";
    }

    // Never the default branch for a text that names none.
    private static BranchName? BranchOf(string? onto) =>
        onto is null
            ? null
            : BranchName.From(onto)
                ?? throw new CommandFailedException(
                    $"'{onto}' is not the name of a branch or commit."
                );

    private static MigrationName NameOf(string move) =>
        MigrationName.From(move)
        ?? throw new CommandFailedException(
            $"'{move}' is not the name of a migration, which is of a-z, 0-9 and '_'."
        );
}
