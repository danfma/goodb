using Goodb.Migrations.Files;
using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;

namespace Goodb.Migrations.Applying;

/// <summary>
/// The migrations in the order of one database: that of its history, then the pending ones. After a rebase it is not
/// the order of the files, which alone was checked, so it has to replay, and to the same schema (031, "Order",
/// <c>ORM242</c>).
/// </summary>
internal static class DatabaseOrder
{
    private const int LinesShown = 3;

    /// <param name="directory">The migrations of the files.</param>
    /// <param name="records">The history, in order; each of its names has a file.</param>
    public static PendingMigrations Of(
        PreparedDirectory directory,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var recorded = FilesOf(directory, records.Select(x => x.Name));
        var pending = directory.Directory.Files.Except(recorded).ToList();
        var order = recorded.Concat(pending).ToList();

        if (order.SequenceEqual(directory.Directory.Files))
        {
            return Pending(directory.InFileOrder, pending, []);
        }

        var replayed = directory.Replay(order);
        var problem = ProblemOf(directory, replayed);

        if (problem is not null)
        {
            var moved = order.Where((x, i) => x != directory.Directory.Files[i]).First();
            var displaced = directory.Directory.Files[order.IndexOf(moved)];

            var message =
                $"This database has {moved.FileName.Name} before {displaced.FileName.Name}, and in that order "
                + $"{problem}. Create the database again.";

            var refusal = MigrationRefusal.Of(DiagnosticDescriptors.OrderDoesNotReplay, message);

            return new PendingMigrations([], refusal, []);
        }

        return Pending(replayed, pending, WarningsOf(directory, order));
    }

    /// <summary>Why a database could not get the rest after these, in this order, or null when it could.</summary>
    /// <param name="directory">The migrations of the files.</param>
    /// <param name="recorded">The names its history would have, in order; each has a file.</param>
    public static string? ProblemAfter(
        PreparedDirectory directory,
        IEnumerable<MigrationName> recorded
    )
    {
        var first = FilesOf(directory, recorded);
        var order = first.Concat(directory.Directory.Files.Except(first)).ToList();

        return order.SequenceEqual(directory.Directory.Files)
            ? null
            : ProblemOf(directory, directory.Replay(order));
    }

    private static List<ReadMigration> FilesOf(
        PreparedDirectory directory,
        IEnumerable<MigrationName> names
    )
    {
        var byName = directory.Directory.Files.ToDictionary(x => x.FileName.Name);

        return [.. names.Select(x => byName[x])];
    }

    private static PendingMigrations Pending(
        OrderedReplay replayed,
        IReadOnlyList<ReadMigration> pending,
        IReadOnlyList<string> warnings
    )
    {
        var names = pending.Select(x => x.FileName.Name).ToHashSet();

        return new PendingMigrations(
            [.. replayed.Migrations.Where(x => names.Contains(x.File.Name))],
            null,
            warnings
        );
    }

    private static string? ProblemOf(PreparedDirectory directory, OrderedReplay replayed)
    {
        // A 'todo' refuses the run by itself, and says nothing about the order.
        var refused = replayed.Replay.Diagnostics.FirstOrDefault(x => x.IsErrorBesidesTodo);

        if (refused is not null)
        {
            return $"the replay stops with {refused.Descriptor.Id}: {refused.Message.TrimEnd('.')}";
        }

        var differences = SchemaOutline.Differences(
            Outline(directory, directory.InFileOrder.Replay),
            Outline(directory, replayed.Replay)
        );

        return differences.Count == 0
            ? null
            : "the schema is not that of the order of the files: it "
                + string.Join("; it ", differences.Take(LinesShown));
    }

    private static IReadOnlySet<string> Outline(PreparedDirectory directory, ReplayResult replay) =>
        SchemaOutline.Of(replay.Final, directory.Directory.Convention, directory.Translation);

    // The replay does not see what a 'sql' block or a data statement does to the rows, so it cannot say that the order makes no difference to it.
    private static IReadOnlyList<string> WarningsOf(
        PreparedDirectory directory,
        IReadOnlyList<ReadMigration> order
    ) =>
        [
            .. order
                .Where((x, i) => x != directory.Directory.Files[i] && SeesRows(x.File))
                .Select(x =>
                    $"{x.FileName.Label} has 'sql' or data statements that run on this database in another order than "
                    + "in the files."
                ),
        ];

    private static bool SeesRows(MigrationFile file) =>
        file.Statements.Any(x => x is SqlBlock or Declare or DataStatement);
}
