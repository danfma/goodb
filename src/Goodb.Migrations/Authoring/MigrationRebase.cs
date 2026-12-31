using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Rebasing;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Authoring;

/// <summary>
/// <c>goodb migration rebase</c> (specs/031, "Rebase"): numbers the migrations of this branch after those of another
/// and writes the lock again. Everything is replayed in the new order before anything is written. It reads no schema.
/// </summary>
internal sealed class MigrationRebase
{
    // Nothing applied knows a migration by its number.
    private const string RenameByHand =
        "so their order is not known. Rename the files to numbers that are free, in the order they have to run, with "
        + "the lines of the lock in that order, then run rebase again.";

    private readonly AuthoredDirectory _directory;
    private readonly bool _isForSqlite;

    /// <param name="directory">The directory of the migrations.</param>
    /// <param name="isForSqlite">Whether the project is of SQLite alone (095).</param>
    public MigrationRebase(AuthoredDirectory directory, bool isForSqlite = false)
    {
        _directory = directory;
        _isForSqlite = isForSqlite;
    }

    /// <summary>
    /// Puts what <paramref name="other"/> does not list after what it does. A branch without a lock to read refuses.
    /// </summary>
    public RebaseResult Onto(BranchLock other) => Make(PlanOnto(other));

    /// <summary>The same, with the lock of that branch, or of the default one when none is named.</summary>
    public async ValueTask<RebaseResult> OntoAsync(
        ILockOfBranch branches,
        BranchName? branch,
        CancellationToken cancellationToken
    )
    {
        var read = branch is { } named
            ? branches.ReadAsync(named, cancellationToken)
            : branches.ReadDefaultAsync(cancellationToken);

        return Onto(await read.ConfigureAwait(false));
    }

    /// <summary>Puts the migration of that name after all the others.</summary>
    public RebaseResult Move(MigrationName name) => Make(PlanMove(name));

    /// <summary>What <see cref="Onto"/> would do, without doing it.</summary>
    public RebasePlan PlanOnto(BranchLock otherLock)
    {
        if (otherLock is not { Text: { } text, Origin: { } origin })
        {
            return Refused(otherLock.Problem, []);
        }

        var (files, own) = Read();
        var reading = MigrationLock.Read(origin, text);

        if (reading.Lock is not { } other)
        {
            return Refused(null, [.. reading.Diagnostics]);
        }

        var problems = files
            .Unnamed.Concat(files.RepeatedNames())
            .Concat(own.HeaderProblems(other.Convention))
            .Concat(own.UnreadableLines())
            .ToList();

        if (problems.Count > 0)
        {
            return Refused(null, problems);
        }

        var byName = files.Files.ToDictionary(x => x.FileName.Name);
        var missing = other.Entries.Where(x => !byName.ContainsKey(x.Name)).ToList();

        if (missing.Count > 0)
        {
            return Refused(MergeFirst(missing, origin), []);
        }

        var listed = new HashSet<MigrationName>(other.Entries.Select(x => x.Name));
        var mine = files.Files.Where(x => !listed.Contains(x.FileName.Name)).ToList();
        var tied = SharingNumbers(mine);

        if (tied.Count > 0)
        {
            return Refused($"Migrations that are new here have one number, {RenameByHand}", tied);
        }

        var reversed = own.OrderProblems([.. mine.Select(x => x.FileName.Name)]).ToList();

        if (reversed.Count > 0)
        {
            return Refused(null, reversed);
        }

        var theirs = other.Entries.Select(x => Listed(byName[x.Name], x, own));
        var order = theirs.Concat(mine.Select(x => OfMine(x, own))).ToList();

        return RebasePlanner.Plan(order, own, other.Convention, _isForSqlite);
    }

    /// <summary>What <see cref="Move"/> would do, without doing it.</summary>
    public RebasePlan PlanMove(MigrationName name)
    {
        var (files, own) = Read();
        var (convention, unreadable) = own.Convention();

        if (convention is not { } written)
        {
            return Refused(null, unreadable);
        }

        var problems = files
            .Unnamed.Concat(files.RepeatedNames())
            .Concat(own.UnreadableLines())
            .Concat(own.FilelessLines(files))
            .ToList();

        if (problems.Count > 0)
        {
            return Refused(null, problems);
        }

        if (files.Files.FirstOrDefault(x => x.FileName.Name == name) is not { } moved)
        {
            return Refused($"There is no migration named '{name}'.", []);
        }

        var others = files.Files.Where(x => x != moved).ToList();
        var tied = SharingNumbers(others);

        if (tied.Count > 0)
        {
            return Refused($"Other migrations have one number, {RenameByHand}", tied);
        }

        var reversed = own.OrderProblems([.. others.Select(x => x.FileName.Name)]).ToList();

        if (reversed.Count > 0)
        {
            return Refused(null, reversed);
        }

        // One that stays keeps the hash of its line, so that a change to it is still told.
        var staying = others.Select(x =>
            own.LineOf(x.FileName.Name, MigrationHash.Of(x.Text)) is { } line
                ? new PlacedMigration(x, line.Hash, line.Hash, line.LanguageVersion)
                {
                    IsRecorded = true,
                }
                : OfMine(x, own)
        );

        return RebasePlanner.Plan([.. staying, OfMine(moved, own)], own, written, _isForSqlite);
    }

    /// <summary>Makes one change of a plan.</summary>
    public void Make(DirectoryChange change) => change.ApplyTo(_directory);

    // Nothing applied knows a migration by its number.
    private static List<DiagnosticInfo> SharingNumbers(IEnumerable<NumberedMigration> files) =>
        [.. NumberedMigrations.SharingNumbers(files, "Give one of them another.")];

    // A write that fails leaves the changes before it, which a second run goes on from.
    private RebaseResult Make(RebasePlan plan)
    {
        var made = new List<RenumberedMigration>();

        try
        {
            foreach (var change in plan.Changes)
            {
                Make(change);

                if (change is MigrationRenaming renaming)
                {
                    made.Add(new RenumberedMigration(renaming.From, renaming.To));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new RebaseResult(
                [],
                [.. made.OrderBy(x => x.To.Number)],
                0,
                IsLockWritten: false
            )
            {
                Interruption = exception.Message,
            };
        }

        return plan.Result;
    }

    private (NumberedMigrations Files, OwnLock Lock) Read()
    {
        var all = _directory.Read();
        var locked = all.Where(x => MigrationDirectoryFile.IsLock(x.Path)).ToList();

        var own = locked is [var one]
            ? OwnLock.From(one.Path, one.Text)
            : OwnLock.From(MigrationLock.FileName, text: null);

        return (NumberedMigrations.Of(all), own);
    }

    // The line of the other lock, as it is. A hash that was rewritten here for the file as it is stays too: rebase
    // computes no hash for a file that the other lock lists.
    private static PlacedMigration Listed(NumberedMigration file, LockEntry other, OwnLock own)
    {
        var current = MigrationHash.Of(file.Text);
        var isRewrittenHere = own.LineOf(other.Name, current)?.Hash == current;

        return new PlacedMigration(
            file,
            isRewrittenHere ? current : other.Hash,
            other.Hash,
            other.LanguageVersion
        )
        {
            IsRecorded = true,
        };
    }

    private static PlacedMigration OfMine(NumberedMigration file, OwnLock own) =>
        PlacedMigration.Of(file, own.Names.Contains(file.FileName.Name));

    private static string MergeFirst(IEnumerable<LockEntry> missing, string origin) =>
        $"{origin} lists {string.Join(", ", missing.Select(x => $"'{x.Name}'"))}, which no file here has. Merge that "
        + "branch first, then run rebase again.";

    private static RebasePlan Refused(string? refusal, IReadOnlyList<DiagnosticInfo> diagnostics) =>
        RebasePlan.Refused(RebaseResult.Refused(refusal, diagnostics));
}
