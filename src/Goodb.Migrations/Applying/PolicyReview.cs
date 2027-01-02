using Goodb.Migrations.Translation;
using Goodb.SourceGeneration.Migrations.Files;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the policies of the schema with those that a database has, and says what is missing and what makes it
/// right: the same words for <c>baseline</c>, <c>apply</c> and <c>status</c>, since the program refuses to run over
/// such a table whichever of them left it so (027, 041, 049).
/// </summary>
/// <param name="Lacking">What is missing, and how it is made; empty when nothing is.</param>
/// <param name="Warnings">
/// What widens the policies that are there, what the database cannot hold, and the tables that have row level security and no
/// policy.
/// </param>
internal sealed record PolicyReview(IReadOnlyList<string> Lacking, IReadOnlyList<string> Warnings)
{
    public IReadOnlyList<string> Notes => [.. Lacking, .. Warnings];

    /// <param name="catalog">The tables of the database.</param>
    /// <param name="source">The migrations of the directory.</param>
    /// <param name="tables">The tables of the applied migrations that the database has.</param>
    /// <param name="applied">Those that the database has, in the order it got them.</param>
    /// <param name="script">The command that writes their SQL.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async ValueTask<PolicyReview> OfAsync(
        ITableLookup catalog,
        IMigrationSource source,
        TableReview tables,
        IReadOnlyList<MigrationName> applied,
        ScriptCommand script,
        CancellationToken cancellationToken
    )
    {
        var migrations = source
            .Sequence.Migrations.Where(x => applied.Contains(x.File.Name))
            .ToList();
        var lacking = new List<string>();
        var scriptless = new List<string>();
        var givers = new HashSet<PreparedMigration>();

        var warnings = new List<string>(
            await ClosedAsync(catalog, source, tables, applied, cancellationToken)
                .ConfigureAwait(false)
        );

        foreach (var table in tables.Reachable.Where(x => x.Declared.Policies.Count > 0))
        {
            var found = await catalog
                .PoliciesOfAsync(table, cancellationToken)
                .ConfigureAwait(false);

            foreach (var policy in found.Lacking)
            {
                lacking.Add(
                    policy.CommentToWrite is { } comment
                        ? WithoutComment(found.Table, policy.Name, comment)
                        : $"{found.Table} is not held by the policy \"{policy.Name}\" of the schema."
                );

                if (migrations.LastOrDefault(x => x.Gives(table.Table, policy.Name)) is { } giver)
                {
                    givers.Add(giver);
                }
                else
                {
                    scriptless.Add(WithoutScript(found.Table, policy.Name));
                }
            }

            if (found.LacksForce)
            {
                lacking.Add(
                    $"{found.Table} does not force row level security on its owner: run "
                        + $"'ALTER TABLE {found.Table} FORCE ROW LEVEL SECURITY;'."
                );
            }

            if (found.Others.Count > 0)
            {
                warnings.Add(Widening(found));
            }

            if (found.UnexpectedForce)
            {
                warnings.Add(
                    $"{found.Table} has FORCE ROW LEVEL SECURITY, which the schema does not declare: "
                        + "migrations will not lift it around data statements; add 'force: true' to its policy "
                        + "if Goodb should manage it."
                );
            }

            if (found.Unholdable is not null)
            {
                warnings.Add(found.Unholdable);
            }
        }

        if (givers.Count > 0)
        {
            lacking.Add(Remedy(script, givers));
        }

        return new PolicyReview([.. lacking, .. scriptless], warnings);
    }

    // The tables with row level security that no policy opens, of the schema or of the database. A policy of the schema that
    // is missing is told as that (ORM554), and one that a pending migration gives needs no declaration: it needs 'apply',
    // and the migration is told of as pending.
    private static async ValueTask<IReadOnlyList<string>> ClosedAsync(
        ITableLookup catalog,
        IMigrationSource source,
        TableReview tables,
        IReadOnlyList<MigrationName> applied,
        CancellationToken cancellationToken
    )
    {
        var closed = new List<RowSecuredTable>();

        foreach (var secured in tables.RowSecured.Where(x => x.Table.Declared.Policies.Count == 0))
        {
            var hasPolicy = await catalog
                .HasPolicyAsync(secured.Table, cancellationToken)
                .ConfigureAwait(false);

            if (!hasPolicy)
            {
                closed.Add(secured);
            }
        }

        if (closed.Count == 0)
        {
            return [];
        }

        var pending = source.Sequence.Migrations.Select(x => x.File.Name).Except(applied);

        var later = source.TablesAfter([.. applied, .. pending]);

        return
        [
            .. closed
                .Where(x => FoundIn(later, x.Table) is not { Declared.Policies.Count: > 0 })
                .Select(Closed),
        ];
    }

    // What the table is once the pending migrations ran, whatever its name is then. One that left is looked for by its name,
    // as the table of a collection that becomes an entity is the same one, of another entity.
    private static PhysicalTable? FoundIn(
        IReadOnlyList<PhysicalTable> later,
        PhysicalTable table
    ) =>
        later.FirstOrDefault(x => x.Id == table.Id && x.EntityId == table.EntityId)
        ?? later.FirstOrDefault(x =>
            x.Table.Schema == table.Table.Schema && x.Table.Name == table.Table.Name
        );

    private static string Closed(RowSecuredTable secured)
    {
        var (name, table) = secured;

        var declaring =
            table.Id == table.EntityId ? "its entity" : "the entity that owns the collection";

        return $"Table {name} has row level security enabled and no policy, so a role that is held to it (the owner too, "
            + $"with FORCE) reads none of its rows. Declare a `postgres::policy(…)` on {declaring} if its rows are to be "
            + "kept apart, or create a policy with `USING (false)` by hand if the table is closed on purpose. "
            + $"`ALTER TABLE {name} DISABLE ROW LEVEL SECURITY` shows all of its rows to every role with a grant.";
    }

    private static string Widening(PolicyFindings found) =>
        $"{found.Table} has permissive policies that the schema does not have: {string.Join(", ", found.Others)}. "
        + "PostgreSQL joins permissive policies with OR, so each of them shows its roles rows that the policy of the "
        + "schema keeps apart, and the program refuses a role that one of them applies to: drop it, or make it "
        + "restrictive.";

    // Goodb did not compare the two, and a policy that is only alike would be taken for that of the schema: so it says.
    private static string WithoutComment(string table, string policy, string comment) =>
        $"{table} has a policy \"{policy}\" without the comment by which Goodb knows its own, so it is not taken for the one of "
        + "the schema, and its condition was not compared. Compare the two: pg_policies has the one of the table, in 'qual' and "
        + "'with_check', and the script of the migration the one of the schema. Only if they hold the same rows, run "
        + $"'{comment};'.";

    // The program refuses to run over such a table, so the person is told what makes it right.
    private static string Remedy(ScriptCommand script, IEnumerable<PreparedMigration> givers)
    {
        var commands = givers
            .OrderBy(x => x.File.Number)
            .Select(x => $"'{script.For(x.File.Number, x.File.Number, x.Drops.Count > 0)}'");

        return "The program refuses to run over a table without its policy: run the statements of the policies in the "
            + $"script of {string.Join(" and ", commands)}, after dropping one of that name if it is there. Those of a "
            + "table that 'adopt' took are in comments there. To exchange a policy that the application wrote, one for "
            + "a role too, see 'A Table Whose Policy Is For A Role' in the guide Existing Databases.";
    }

    // SQL of a person, in a 'declare', gave the table another name, and its policy went with it.
    private static string WithoutScript(string table, string policy) =>
        $"No script has the policy \"{policy}\" for {table}, which got this name after it: the program refuses to run "
        + "over the table until it has the policy. Take its statements from the script of the migration that brought it, "
        + "and write this name in them.";
}
