using System.Data.Common;
using Goodb.SourceGeneration.Diagnostics;

namespace Goodb.Migrations.Applying;

/// <summary>
/// Compares the external entities with the tables that a database has for them (049), and the external views with its
/// views (099). When it does so is for <see cref="ExternalDeclarations"/> to say.
/// </summary>
internal static class ExternalTableCheck
{
    /// <returns>Why the database does not have what the external entities declare (<c>ORM436</c>), or null.</returns>
    public static async ValueTask<MigrationRefusal?> RefusalAsync(
        ITableLookup catalog,
        IReadOnlyList<AskedExternal> externals,
        CancellationToken cancellationToken
    )
    {
        var differences = await DifferencesAsync(catalog, externals, cancellationToken)
            .ConfigureAwait(false);

        return differences.Count == 0
            ? null
            : MigrationRefusal.Of(
                DiagnosticDescriptors.ExternalTableDiffers,
                $"The {Lacking(externals)}{string.Join("\n  ", differences)}"
            );
    }

    /// <summary>Asks for what the migrations before this one may have made, before anything of it runs (#331).</summary>
    /// <returns>Why the migration does not begin (<c>ORM436</c>), or null.</returns>
    public static async ValueTask<MigrationRefusal?> RefusalBeforeAsync(
        IRunLock held,
        ITableLookup catalog,
        PreparedMigration migration,
        IReadOnlyList<AskedExternal> externals,
        IReadOnlyList<string> applied,
        CancellationToken cancellationToken
    )
    {
        if (externals.Count == 0)
        {
            return null;
        }

        try
        {
            // Nothing is looked for under what the migration before left set.
            await held.ResetAsync(cancellationToken).ConfigureAwait(false);

            var differences = await DifferencesAsync(catalog, externals, cancellationToken)
                .ConfigureAwait(false);

            return differences.Count == 0
                ? null
                : MigrationRefusal.WithoutItsExternals(
                    migration,
                    $"the {Lacking(externals)}{string.Join("\n  ", differences)}",
                    applied
                );
        }
        catch (DbException failure)
        {
            return MigrationRefusal.NotApplied(
                migration,
                $"What it declares external could not be looked for: {failure.Message}",
                applied
            );
        }
    }

    /// <summary>What is said before the differences, each on a line of its own; it goes on after "the".</summary>
    public static string Lacking(IReadOnlyList<AskedExternal> externals) =>
        $"database does not have what the external {(externals.Any(x => x.Table.External!.IsView) ? "entities and views" : "entities")} declare:\n  ";

    private static async ValueTask<IReadOnlyList<string>> DifferencesAsync(
        ITableLookup catalog,
        IReadOnlyList<AskedExternal> externals,
        CancellationToken cancellationToken
    )
    {
        var differences = new List<string>();

        foreach (var external in externals)
        {
            differences.AddRange(
                await catalog
                    .DifferencesOfExternalAsync(external, cancellationToken)
                    .ConfigureAwait(false)
            );
        }

        // Two declarations of one table may miss the same of it.
        return [.. differences.Distinct()];
    }
}
