namespace Goodb.Migrations.Translation;

/// <summary>
/// Whether a migration may <c>adopt</c> an index (063), or a column that the database computes (116). <c>apply</c> looks for it before anything of the migration runs,
/// under the names that the whole migration gives it: the two only agree where the migration leaves what the index is
/// over as it was.
/// </summary>
/// <param name="before">The tables that the database has before the migration, the external ones among them.</param>
/// <param name="after">The tables as the whole migration leaves them.</param>
/// <param name="origins">What the whole migration makes of each member.</param>
/// <param name="database">What the database that the migration is for decides.</param>
internal sealed class AdoptionRules(
    IReadOnlyList<PhysicalTable> before,
    IReadOnlyList<PhysicalTable> after,
    MemberOrigins origins,
    IDatabaseTranslation database
)
{
    private const string LeftOut = "leave the 'adopt' out";

    private const string Later =
        "write the 'adopt' in a migration of its own, after this one, with the names that it gives";

    /// <summary>Why the migration may not adopt the index, with the way out, or null.</summary>
    public string? ProblemOf(AdoptedIndex index)
    {
        if (index.Table is not { } table)
        {
            return Told(index, "takes its entity away in the same statements", LeftOut);
        }

        var was = before.FirstOrDefault(x => x.Id == table);
        var will = after.FirstOrDefault(x => x.Id == table);

        if (was is null)
        {
            return Told(index, "makes its table", "use 'add', which makes the index");
        }

        if (will is null)
        {
            return Told(index, "drops its table", LeftOut);
        }

        if (was.Table != will.Table)
        {
            return Told(index, "renames or moves its table", Later);
        }

        if (
            ColumnsOf(index, was, will).FirstOrDefault(x => !IsKept(x, was, will, table)) is
            { } column
        )
        {
            return Told(index, $"renames, drops or makes again the column \"{column}\"", Later);
        }

        if (origins.RemovedIndexes.Contains((table, index.Name)))
        {
            return Told(
                index,
                "removes an index of that name from its table",
                "write the 'remove' in a migration before this one, and the 'adopt' in one after it, once the "
                    + "database has the index"
            );
        }

        // Whatever took it away, nothing would look for it.
        return index.Held is null
            ? Told(index, "leaves no index of that name to look for", LeftOut)
            : null;
    }

    /// <summary>Why the migration may not adopt the column, with the way out, or null.</summary>
    public string? ProblemOf(AdoptedColumn column)
    {
        var was = before.FirstOrDefault(x => x.Id == column.Table);
        var will = after.FirstOrDefault(x => x.Id == column.Table);

        if (column is not { Table: { } table, Held: { } held } || will is null)
        {
            return Told(column, "takes it or its entity away", LeftOut);
        }

        if (was is null)
        {
            return Told(column, "makes its table", "use 'add', which makes the column");
        }

        if (was.Table != will.Table)
        {
            return Told(column, "renames or moves its table", Later);
        }

        if (was.Columns.Any(x => x.Definition.Name == held.Name))
        {
            return Told(
                column,
                "drops or renames another column of that name",
                "write that in a migration before this one"
            );
        }

        if (
            !will.Columns.Any(x => x.Definition.Name == held.Name && x.Definition.Kept == held.Kept)
        )
        {
            return Told(column, "drops, renames or makes again that column", Later);
        }

        return held.Kept!.Columns.FirstOrDefault(x => !IsKept(x, was, will, table)) is { } read
            ? Told(column, $"makes, renames, drops or makes again the column \"{read}\"", Later)
            : null;
    }

    private static string Told(AdoptedColumn column, string what, string wayOut) =>
        $"'adopt' of the column \"{column.Held?.Name ?? column.Member}\" is judged against the database as it is "
        + $"before this migration, which {what}: {wayOut}";

    // The columns that the index is over: those of its key, those that it includes and those that its condition names,
    // under the names they had, those they have where the 'adopt' says them and those they get. One whose statements
    // leave no index has those of its members.
    private IEnumerable<string> ColumnsOf(
        AdoptedIndex index,
        PhysicalTable was,
        PhysicalTable will
    ) =>
        index.Held is { } held
            ? held
                .Columns.SelectMany(x => x.ReadColumns)
                .Concat(held.Include)
                .Concat(
                    was.Columns.Concat(will.Columns)
                        .Select(x => x.Definition.Name)
                        .Concat(index.TableColumns)
                        .Where(x => database.ConditionReads(held, x))
                )
                .Distinct()
            : was
                .Columns.Where(x => index.Members.Contains(x.Member))
                .Select(x => x.Definition.Name);

    // A column is the one that it was when its member was that of the column of its name before, whatever the member is
    // called now, and it holds the same value of the target of a reference to a key of several.
    private bool IsKept(string column, PhysicalTable was, PhysicalTable will, int table) =>
        was.Columns.FirstOrDefault(x => x.Definition.Name == column) is { } before
        && will.Columns.FirstOrDefault(x => x.Definition.Name == column) is { } now
        && origins.Before(new MemberKey(table, now.Member)) == before.Member
        && before.Path.SequenceEqual(
            now.Path.Select(x => x with { Member = origins.Before(x) ?? string.Empty })
        );

    private static string Told(AdoptedIndex index, string what, string wayOut) =>
        $"'adopt' of the index \"{index.Name}\" is judged against the database as it is before this migration, which "
        + $"{what}: {wayOut}";
}
