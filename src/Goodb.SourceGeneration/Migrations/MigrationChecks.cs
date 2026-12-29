using System.Collections.Immutable;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Replay;
using Goodb.SourceGeneration.Reporting;
using Microsoft.CodeAnalysis;

namespace Goodb.SourceGeneration.Migrations;

/// <summary>
/// The branch of the pipeline that reads the migrations and the lock (specs/031, piece E), replays them and reports on
/// both. It shares
/// no file with the branches that generate code, and generates none.
/// </summary>
internal static class MigrationChecks
{
    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<ProjectSettings> config
    )
    {
        var naming = config.Select(static (x, _) => x.Naming);

        // GoodbMigrationChecks=false turns it off: the tool builds so, or the errors would stop what resolves them.
        var enabled = context.AnalyzerConfigOptionsProvider.Select(
            static (provider, _) =>
            {
                provider.GlobalOptions.TryGetValue(
                    "build_property." + MigrationCheckSetting.PropertyName,
                    out var value
                );

                return MigrationCheckSetting.Parse(value);
            }
        );

        var files = context
            .AdditionalTextsProvider.Where(static x => MigrationDirectoryFile.IsOne(x.Path))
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

        var warned = files
            .Combine(config)
            .SelectMany(
                static (pair, _) =>
                    GivenFiles.ReadOnce(pair.Left, pair.Right, x => x.Path, x => x.Text)
            )
            .Where(static x => MigrationDirectoryFile.IsMigrationOfEitherExtension(x.Path));

        context.RegisterSourceOutput(
            warned,
            static (productionContext, file) =>
            {
                foreach (var warning in LineEndWarnings.Of(file.Path, file.Text, isMigration: true))
                {
                    productionContext.ReportDiagnostic(warning.ToDiagnostic());
                }
            }
        );

        var set = files
            .Combine(config)
            .Select(
                static (pair, _) =>
                    MigrationSet.Read(
                        GivenFiles.ReadOnce(pair.Left, pair.Right, x => x.Path, x => x.Text)
                    )
            )
            .WithTrackingName(TrackingNames.CheckMigrations);

        context.RegisterSourceOutput(
            set.Combine(naming),
            static (productionContext, pair) =>
            {
                var (migrations, convention) = pair;

                if (migrations.ConventionProblem(convention) is { } problem)
                {
                    productionContext.ReportDiagnostic(problem.ToDiagnostic());
                }

                foreach (var diagnostic in migrations.Diagnostics)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );

        Replay(context, set, config.Select(static (x, _) => x.Database));
    }

    // Each file is parsed by itself, so that an edit of one parses that one alone. Without migrations there is nothing
    // to replay.
    private static void Replay(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<MigrationSet> set,
        IncrementalValueProvider<TargetDatabase> database
    )
    {
        var parsed = set.SelectMany(
                static (migrations, _) =>
                    migrations.Replayable is { } replayable
                        ? replayable.Files.Select(x =>
                            (File: x, IsAdded: migrations.Added.Contains(x))
                        )
                        : []
            )
            .Select(static (x, _) => MigrationParser.Parse(x.File.Path, x.File.Text, x.IsAdded))
            .WithTrackingName(TrackingNames.ParseMigrations)
            .Collect();

        var convention = set.Select(static (migrations, _) => migrations.Replayable?.Convention);

        var diagnostics = parsed
            .Combine(convention)
            .Combine(database)
            .Select(
                static (pair, _) =>
                    pair.Left.Right is { } written
                        ? Replayed(pair.Left.Left, written, pair.Right)
                        : new EquatableArray<DiagnosticInfo>([])
            )
            .WithTrackingName(TrackingNames.ReplayMigrations);

        context.RegisterSourceOutput(
            diagnostics,
            static (productionContext, found) =>
            {
                foreach (var diagnostic in found)
                {
                    productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
                }
            }
        );
    }

    private static EquatableArray<DiagnosticInfo> Replayed(
        ImmutableArray<MigrationFile> files,
        NamingConvention convention,
        TargetDatabase database
    ) => new([.. MigrationReplay.Run(files, convention, database).Diagnostics]);
}
