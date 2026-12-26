using Goodb.Migrations.Applying;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Parsing.Migrations;

namespace Goodb.Migrations.Translation;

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
        TranslatedDirectory directory,
        IReadOnlyList<HistoryRecord> records
    )
    {
        var byName = directory.Files.ToDictionary(x => x.FileName.Name);
        var recorded = records.Select(x => byName[x.Name]).ToList();
        var pending = directory.Files.Except(recorded).ToList();
        var order = recorded.Concat(pending).ToList();

        if (order.SequenceEqual(directory.Files))
        {
            return Pending(directory.InFileOrder, pending, []);
        }

        var replayed = directory.Replay(order);
        var problem = ProblemOf(directory, replayed);

        if (problem is not null)
        {
            var moved = order.Where((x, i) => x != directory.Files[i]).First();
            var displaced = directory.Files[order.IndexOf(moved)];

            var message =
                $"This database has {moved.FileName.Name} before {displaced.FileName.Name}, and in that order "
                + $"{problem}. Create the database again.";

            var refusal = MigrationRefusal.Of(DiagnosticDescriptors.OrderDoesNotReplay, message);

            return new PendingMigrations([], refusal, []);
        }

        return Pending(replayed, pending, WarningsOf(directory, order));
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

    private static string? ProblemOf(TranslatedDirectory directory, OrderedReplay replayed)
    {
        // A 'todo' refuses the run by itself, and says nothing about the order.
        var refused = replayed.Replay.Diagnostics.FirstOrDefault(x =>
            x.Descriptor != DiagnosticDescriptors.UndecidedChange
        );

        if (refused is not null)
        {
            return $"the replay stops with {refused.Descriptor.Id}: {refused.Message.TrimEnd('.')}";
        }

        var differences = SchemaOutline.Differences(
            SchemaOutline.Of(directory.InFileOrder.Replay.Final, directory.Convention),
            SchemaOutline.Of(replayed.Replay.Final, directory.Convention)
        );

        return differences.Count == 0
            ? null
            : "the schema is not that of the order of the files: it "
                + string.Join("; it ", differences.Take(LinesShown));
    }

    // The replay does not see what a 'sql' block does, so it cannot say that the order makes no difference to it.
    private static IReadOnlyList<string> WarningsOf(
        TranslatedDirectory directory,
        IReadOnlyList<ReadMigration> order
    ) =>
        [
            .. order
                .Where((x, i) => x != directory.Files[i] && RunsSql(x.File))
                .Select(x =>
                    $"{x.FileName.Label} has 'sql' that runs on this database in another order than in the files."
                ),
        ];

    private static bool RunsSql(MigrationFile file) =>
        file.Statements.Any(x => x is SqlBlock or Declare);
}
