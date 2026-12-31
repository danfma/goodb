using System.Collections.Generic;
using System.IO;
using System.Linq;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Authoring.Rebasing;

/// <summary>What it takes to give the migrations a new order, once they replay in it.</summary>
internal static class RebasePlanner
{
    private const string NothingChanged =
        "Nothing was changed. Edit one of the two files and run rebase again.";

    // Nothing is written until the whole of the new order has replayed.
    public static RebasePlan Plan(
        IReadOnlyList<PlacedMigration> order,
        OwnLock own,
        NamingConvention convention,
        bool isForSqlite
    )
    {
        var (replay, _) = MigrationReplay.RunWhereverItHolds(
            [.. order.Select(x => ReadMigration.Of(x.File, isAdded: !x.IsRecorded).File)],
            convention,
            isForSqlite
        );

        var broken = replay.Diagnostics.Where(x => x.IsErrorBesidesTodo).ToList();

        if (broken.Count > 0)
        {
            return RebasePlan.Refused(RebaseResult.Refused(NothingChanged, broken));
        }

        var renamings = Renamings(order);
        var lockText = IsRight(own, order, convention) ? null : LockTextOf(own, order, convention);

        var changes = new List<DirectoryChange>(renamings);

        if (lockText is not null)
        {
            changes.Add(new LockWriting(lockText));
        }

        var renumbered = renamings
            .OrderBy(x => x.To.Number)
            .Select(x => new RenumberedMigration(x.From, x.To));

        var result = new RebaseResult(
            [.. StaleHashes(order)],
            [.. renumbered],
            order.Count,
            IsLockWritten: lockText is not null
        )
        {
            Dropped = Dropped(own, order),
        };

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

    // Whether the lock says what it would be made to say. Without a migration there is none to make.
    private static bool IsRight(
        OwnLock own,
        IReadOnlyList<PlacedMigration> order,
        NamingConvention convention
    )
    {
        if (own.Text is not { } text)
        {
            return order.Count == 0;
        }

        return MigrationLock.Read(MigrationLock.FileName, text).Lock is { } read
            && read.Convention == convention
            && read.Entries.Count == order.Count
            && read.Entries.Zip(order)
                .All(x =>
                    x.First.Name == x.Second.File.FileName.Name
                    && x.First.LanguageVersion == x.Second.LanguageVersion
                    && x.First.Hash == x.Second.Hash
                );
    }

    // With the mark and the line ends that the lock of the directory had.
    private static string LockTextOf(
        OwnLock own,
        IReadOnlyList<PlacedMigration> order,
        NamingConvention convention
    )
    {
        var mark = own.Text?.StartsWith('\uFEFF') == true ? "\uFEFF" : string.Empty;

        var lines = order.Select(x =>
            LockText.Line(x.File.FileName.Name, x.Hash, x.LanguageVersion)
        );

        return mark + LockText.Of(convention, lines, LockText.NewLineOf(own.Text));
    }

    private static List<MigrationName> Dropped(OwnLock own, IEnumerable<PlacedMigration> order)
    {
        var placed = new HashSet<MigrationName>(order.Select(x => x.File.FileName.Name));

        return [.. own.Names.Where(x => !placed.Contains(x))];
    }

    // Of the names that the files have once the changes are made.
    private static IEnumerable<DiagnosticInfo> StaleHashes(IReadOnlyList<PlacedMigration> order) =>
        order
            .Select((x, i) => (Placed: x, Name: MigrationFileName.Of(i + 1, x.File.FileName.Name)))
            .Where(x => x.Placed.HeldTo != MigrationHash.Of(x.Placed.File.Text))
            .Select(x => new DiagnosticInfo(
                DiagnosticDescriptors.StaleMigrationHash,
                new LocationInfo(Renamed(x.Placed.File, x.Name), default, default),
                new EquatableArray<string>([x.Name.Label])
            ));

    private static string Renamed(NumberedMigration file, MigrationFileName name) =>
        file.FileName.Number == name.Number
            ? file.Path
            : Path.Combine(Path.GetDirectoryName(file.Path) ?? string.Empty, name.FileName);
}
