using System.Linq;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Reporting;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Migrations;

/// <summary>
/// The branch of the pipeline that reads the migrations and the lock (specs/031, piece E) and reports on them. It shares
/// no file with the branches that generate code, and generates none.
/// </summary>
internal static class MigrationChecks
{
    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<NamingConvention> naming
    )
    {
        // GoodbMigrationChecks=false turns it off: the tool builds so, or the errors would stop what resolves them.
        var enabled = context.AnalyzerConfigOptionsProvider.Select(
            static (provider, _) =>
                !(
                    provider.GlobalOptions.TryGetValue(
                        "build_property.GoodbMigrationChecks",
                        out var value
                    ) && value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase)
                )
        );

        var files = context
            .AdditionalTextsProvider.Where(static x => IsMigration(x.Path) || IsLock(x.Path))
            .Combine(enabled)
            .Where(static x => x.Right)
            .Select(
                static (pair, cancellationToken) =>
                    new MigrationDirectoryFile(
                        pair.Left.Path,
                        pair.Left.GetText(cancellationToken)?.ToString() ?? string.Empty
                    )
            )
            .WithTrackingName(TrackingNames.LoadMigrationFiles)
            .Collect();

        var set = files
            .Combine(naming)
            .Select(
                static (pair, _) =>
                {
                    // A file that is listed twice is one file.
                    var given = pair
                        .Left.GroupBy(x => x.Path, StringComparer.Ordinal)
                        .Select(x => x.First())
                        .ToList();

                    return MigrationSet.Read(
                        [.. given.Where(x => IsMigration(x.Path))],
                        [.. given.Where(x => IsLock(x.Path))],
                        pair.Right
                    );
                }
            )
            .WithTrackingName(TrackingNames.CheckMigrations);

        context.RegisterSourceOutput(
            set,
            static (productionContext, migrations) =>
            {
                foreach (var diagnostic in migrations.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }

                // specs/031, piece E: the replay of migrations.Files is called here.
            }
        );
    }

    private static bool IsMigration(string path) =>
        path.EndsWith(MigrationFileName.Extension, StringComparison.Ordinal);

    private static bool IsLock(string path) =>
        string.Equals(
            path.Split('/', '\\').Last(),
            MigrationLock.FileName,
            StringComparison.Ordinal
        );
}
