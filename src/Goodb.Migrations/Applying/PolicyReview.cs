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
        var warnings = new List<string>(tables.ClosedByRowSecurity.Select(Closed));

        foreach (var table in tables.Reachable.Where(x => x.Declared.Policies.Count > 0))
        {
            var found = await catalog
                .PoliciesOfAsync(table, cancellationToken)
                .ConfigureAwait(false);

            foreach (var policy in found.Lacking)
            {
                lacking.Add($"{found.Table} is not held by the policy \"{policy}\" of the schema.");

                if (migrations.LastOrDefault(x => x.Gives(table.Table, policy)) is { } giver)
                {
                    givers.Add(giver);
                }
                else
                {
                    scriptless.Add(WithoutScript(found.Table, policy));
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

    private static string Closed(string table) =>
        $"Table {table} has row level security enabled and no policy, so a role that does not own it reads none of its "
        + $"rows. Run `ALTER TABLE {table} DISABLE ROW LEVEL SECURITY`, or declare a `postgres::policy(…)`.";

    private static string Widening(PolicyFindings found) =>
        $"{found.Table} has permissive policies that the schema does not have: {string.Join(", ", found.Others)}. "
        + "PostgreSQL joins permissive policies with OR, so each of them shows its roles rows that the policy of the "
        + "schema keeps apart, and the program refuses a role that one of them applies to: drop it, or make it "
        + "restrictive.";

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
