using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Rebasing;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring;

/// <summary>
/// <c>goodb migration rebase</c> (specs/031, "Rebase"): numbers the migrations of this branch after those of another
/// and writes the lock again. Everything is replayed in the new order before anything is written. It reads no schema.
/// </summary>
internal sealed class MigrationRebase
{
    private const string NothingChanged =
        "Nothing was changed. Edit one of the two files and run rebase again.";

    private readonly MigrationDirectory _directory;

    public MigrationRebase(MigrationDirectory directory) => _directory = directory;

    /// <summary>Puts what <paramref name="otherLock"/> does not list after what it does.</summary>
    public RebaseResult Onto(string otherLock) => Make(PlanOnto(otherLock));

    /// <summary>The same, with the lock that <paramref name="branches"/> gives.</summary>
    public RebaseResult Onto(ILockOfBranch branches, string? branch)
    {
        var read = branches.Read(branch);

        return read.Text is { } text ? Onto(text) : RebaseResult.Refused(read.Problem);
    }

    /// <summary>Puts the migration of that name after all the others.</summary>
    public RebaseResult Move(string name) => Make(PlanMove(name));

    /// <summary>What <see cref="Onto(string)"/> would do, without doing it.</summary>
    public RebasePlan PlanOnto(string otherLock)
    {
        var (files, own) = Read();
        var reading = MigrationLock.Read(MigrationLock.FileName, otherLock);

        if (reading.Lock is not { } other)
        {
            return Refused(null, [.. reading.Diagnostics]);
        }

        var problems = FileProblems(files, other.Convention)
            .Concat(own.HeaderProblems(other.Convention))
            .Concat(own.NewerLines())
            .ToList();

        if (problems.Count > 0)
        {
            return Refused(null, problems);
        }

        var byName = files.Numbered.ToDictionary(x => x.FileName.Name);
        var missing = other.Entries.Where(x => !byName.ContainsKey(x.Name)).ToList();

        if (missing.Count > 0)
        {
            return Refused(MergeFirst(missing), []);
        }

        var listed = new HashSet<MigrationName>(other.Entries.Select(x => x.Name));
        var mine = files.Numbered.Where(x => !listed.Contains(x.FileName.Name)).ToList();
        var tied = SharingNumbers(mine);

        if (tied.Count > 0)
        {
            return Refused(
                "Migrations that are new here have one number, so their order is not known. Name the one that comes "
                    + "last with 'rebase --move <name>'.",
                tied
            );
        }

        var theirs = other.Entries.Select(x => new PlacedMigration(
            byName[x.Name],
            x.Hash,
            x.LanguageVersion,
            IsMoved: false
        ));

        return Plan([.. theirs, .. mine.Select(Moved)], own, other.Convention);
    }

    /// <summary>What <see cref="Move"/> would do, without doing it.</summary>
    public RebasePlan PlanMove(string name)
    {
        var (files, own) = Read();
        var (convention, unreadable) = own.Convention();

        if (convention is not { } written)
        {
            return Refused(null, unreadable);
        }

        var lines = own.Lines();

        var problems = FileProblems(files, written)
            .Concat(own.NewerLines())
            .Concat(FilelessLines(files, own, lines.Keys))
            .ToList();

        if (problems.Count > 0)
        {
            return Refused(null, problems);
        }

        if (files.Numbered.FirstOrDefault(x => x.FileName.Name.Value == name) is not { } moved)
        {
            return Refused($"There is no migration named '{name}'.", []);
        }

        var others = files.Numbered.Where(x => x != moved).ToList();
        var tied = SharingNumbers(others);

        if (tied.Count > 0)
        {
            return Refused(
                "Other migrations have one number, so their order is not known. Move another one first.",
                tied
            );
        }

        var staying = others.Select(x =>
            lines.TryGetValue(x.FileName.Name, out var line)
                ? new PlacedMigration(x, line.Hash, line.LanguageVersion, IsMoved: false)
                : Moved(x)
        );

        return Plan([.. staying, Moved(moved)], own, written);
    }

    /// <summary>Makes one change of a plan.</summary>
    public void Make(DirectoryChange change)
    {
        switch (change)
        {
            case MigrationRenaming renaming:
                _directory.Rename(renaming.From, renaming.To);
                break;
            case LockWriting writing:
                _directory.WriteLock(writing.Text);
                break;
            default:
                throw new System.NotSupportedException(change.GetType().Name);
        }
    }

    private RebaseResult Make(RebasePlan plan)
    {
        foreach (var change in plan.Changes)
        {
            Make(change);
        }

        return plan.Result;
    }

    private (MigrationFiles Files, OwnLock Lock) Read()
    {
        var all = _directory.Read();
        var locked = all.Where(x => MigrationDirectoryFile.IsLock(x.Path)).ToList();

        var own = locked is [var one]
            ? OwnLock.From(one.Path, one.Text)
            : OwnLock.From(MigrationLock.FileName, text: null);

        return (MigrationFiles.Of(all), own);
    }

    // Nothing is written until the whole of the new order has replayed.
    private static RebasePlan Plan(
        IReadOnlyList<PlacedMigration> order,
        OwnLock own,
        NamingConvention convention
    )
    {
        var (_, replayed) = ReplayedDirectory.Replay(
            order.Select(x => new MigrationDirectoryFile(x.File.Path, x.File.Text)),
            convention
        );

        // A 'todo' is work that is left, not an order that does not work.
        var broken = replayed
            .Where(x => x.IsError && x.Descriptor != DiagnosticDescriptors.UndecidedChange)
            .ToList();

        if (broken.Count > 0)
        {
            return Refused(NothingChanged, broken);
        }

        var renamings = Renamings(order);
        var lockText = IsRight(own, order, convention) ? null : LockTextOf(own, order, convention);

        var changes = new List<DirectoryChange>(renamings);

        if (lockText is not null)
        {
            changes.Add(new LockWriting(lockText));
        }

        var result = new RebaseResult(
            [.. StaleHashes(order)],
            [
                .. renamings
                    .OrderBy(x => x.To.Number)
                    .Select(x => new RenumberedMigration(x.From.Label, x.To.Label)),
            ],
            order.Count,
            IsLockWritten: lockText is not null
        );

        return new RebasePlan(result, changes);
    }

    // No two have one target, which has the name of its source. What is left is the order: an interruption must leave
    // numbers that still give it. So those that go up go first, from the last, and then those that go down, from the
    // first.
    private static List<MigrationRenaming> Renamings(IReadOnlyList<PlacedMigration> order)
    {
        var renamings = order
            .Select(
                (x, i) =>
                    new MigrationRenaming(
                        x.File.FileName,
                        MigrationFileName.Of(i + 1, x.File.FileName.Name)
                    )
            )
            .Where(x => x.From.Number != x.To.Number)
            .ToList();

        return
        [
            .. renamings.Where(x => x.To.Number > x.From.Number).Reverse(),
            .. renamings.Where(x => x.To.Number < x.From.Number),
        ];
    }

    // Whether the lock says what it would be made to say. One of the others whose hash was rewritten here is right too.
    private static bool IsRight(
        OwnLock own,
        IReadOnlyList<PlacedMigration> order,
        NamingConvention convention
    )
    {
        if (
            own.Text is not { } text
            || MigrationLock.Read(MigrationLock.FileName, text).Lock is not { } read
            || read.Convention != convention
            || read.Entries.Count != order.Count
        )
        {
            return false;
        }

        return read
            .Entries.Zip(order)
            .All(x =>
                x.First.Name == x.Second.File.FileName.Name
                && x.First.LanguageVersion == x.Second.LanguageVersion
                && (
                    x.First.Hash == x.Second.Hash
                    || !x.Second.IsMoved && x.First.Hash == MigrationHash.Of(x.Second.File.Text)
                )
            );
    }

    // With the mark and the line ends that the lock of the directory had.
    private static string LockTextOf(
        OwnLock own,
        IReadOnlyList<PlacedMigration> order,
        NamingConvention convention
    )
    {
        var newLine =
            own.Text?.Contains("\r\n", System.StringComparison.Ordinal) == true ? "\r\n" : "\n";
        var mark = own.Text?.StartsWith('\uFEFF') == true ? "\uFEFF" : string.Empty;

        var lines = order.Select(x =>
            LockText.Line(x.File.FileName.Name, x.Hash, x.LanguageVersion)
        );

        return mark + LockText.Of(convention, lines, newLine);
    }

    private static IEnumerable<DiagnosticInfo> StaleHashes(IEnumerable<PlacedMigration> order) =>
        order
            .Where(x => x.Hash != MigrationHash.Of(x.File.Text))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.StaleMigrationHash,
                new LocationInfo(x.File.Path, default, default),
                new EquatableArray<string>([x.File.FileName.Label])
            ));

    // A file whose name is none, and a name that two files have, whatever their order.
    private static IEnumerable<DiagnosticInfo> FileProblems(
        MigrationFiles files,
        NamingConvention convention
    )
    {
        // With a lock that lists nothing: what it says about the lock is left out.
        var set = MigrationSet.Read([
            .. files.All,
            new MigrationDirectoryFile(MigrationLock.FileName, MigrationLock.HeaderFor(convention)),
        ]);

        return set.Diagnostics.Where(x =>
            x.Descriptor == DiagnosticDescriptors.UnusableMigrationName
            || x.Location is { } location
                && MigrationDirectoryFile.IsMigration(location.FilePath)
                && MigrationFileName.From(location.FilePath) is null
        );
    }

    // ORM231, as for a directory; only the files that are asked about.
    private static List<DiagnosticInfo> SharingNumbers(IEnumerable<NumberedMigration> files) =>
        [
            .. files
                .GroupBy(x => x.FileName.Number)
                .Where(x => x.Count() > 1)
                .SelectMany(sharing =>
                    sharing
                        .Skip(1)
                        .Select(x => new DiagnosticInfo(
                            DiagnosticDescriptors.RepeatedMigrationNumber,
                            new LocationInfo(x.Path, default, default),
                            new EquatableArray<string>([
                                sharing.First().FileName.Label,
                                x.FileName.Label,
                                sharing.Key.ToString(
                                    System.Globalization.CultureInfo.InvariantCulture
                                ),
                            ])
                        ))
                ),
        ];

    // Writing the lock again would forget these lines.
    private static IEnumerable<DiagnosticInfo> FilelessLines(
        MigrationFiles files,
        OwnLock own,
        IEnumerable<MigrationName> listed
    )
    {
        var present = new HashSet<MigrationName>(files.Numbered.Select(x => x.FileName.Name));

        return listed
            .Where(x => !present.Contains(x))
            .Select(x =>
                own.Mismatch(
                    $"{MigrationLock.FileName} lists '{x}', which no file has. Restore the file, or take its line out."
                )
            );
    }

    private static PlacedMigration Moved(NumberedMigration file) =>
        new(file, MigrationHash.Of(file.Text), MigrationLanguageVersion.Current, IsMoved: true);

    private static string MergeFirst(IEnumerable<LockEntry> missing) =>
        $"The lock of the other branch lists {string.Join(", ", missing.Select(x => $"'{x.Name}'"))}, which no file "
        + "here has. Merge that branch first ('git merge' or 'git rebase'), then run rebase again.";

    private static RebasePlan Refused(string? refusal, IReadOnlyList<DiagnosticInfo> diagnostics) =>
        RebasePlan.Refused(RebaseResult.Refused(refusal, diagnostics));
}
