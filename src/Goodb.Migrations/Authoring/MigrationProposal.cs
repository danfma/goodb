using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Planning;
using Goodb.Migrations.Files;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring;

/// <summary>A migration that may be written, and the lock that then lists it.</summary>
internal sealed record ProposedFile(MigrationFileName FileName, string Text, string LockText);

/// <summary>
/// What <c>create</c> would write for a project, found without writing anything: <c>create</c> then writes it, and
/// <c>status</c> tells it as drift, so that there is drift exactly when <c>create</c> would write (031, "Commands").
/// </summary>
/// <param name="Diagnostics">What there is to tell: with an error among them there is no file.</param>
/// <param name="File">The file to write, or null when there is nothing to write or something keeps from it.</param>
internal sealed record MigrationProposal(
    IReadOnlyList<DiagnosticInfo> Diagnostics,
    ProposedFile? File
)
{
    /// <summary>The <c>todo</c> of the file (<c>ORM237</c>).</summary>
    public IReadOnlyList<DiagnosticInfo> Undecided { get; init; } = [];

    /// <summary>The entities that the plan left for a later <c>create</c>.</summary>
    public IReadOnlyList<string> Unwritten { get; init; } = [];

    /// <param name="files">The migrations and the lock of the directory.</param>
    /// <param name="request">What is asked for.</param>
    public static MigrationProposal Of(
        IReadOnlyList<MigrationDirectoryFile> files,
        MigrationRequest request
    )
    {
        var written = request.Sources.Select(x => x.NamingConvention).Distinct().ToList();

        return ProjectConvention.Of(request.Sources) is { } convention
            ? Of(WithLineFeeds(files), WithLineFeeds(request), convention)
            : new MigrationProposal([Mismatch(ConventionProblem(written))], null);
    }

    // Git may change the line ends of a text over several lines, in the schema or in a migration, and no one wrote that.
    private static IReadOnlyList<MigrationDirectoryFile> WithLineFeeds(
        IReadOnlyList<MigrationDirectoryFile> files
    ) =>
        [
            .. files.Select(x =>
                MigrationDirectoryFile.IsLock(x.Path)
                    ? x
                    : x with
                    {
                        Text = LineEnds.AsLineFeeds(x.Text),
                    }
            ),
        ];

    private static MigrationRequest WithLineFeeds(MigrationRequest request) =>
        request with
        {
            Sources =
            [
                .. request.Sources.Select(x => x with { Text = LineEnds.AsLineFeeds(x.Text) }),
            ],
        };

    private static MigrationProposal Of(
        IReadOnlyList<MigrationDirectoryFile> files,
        MigrationRequest request,
        NamingConvention convention
    )
    {
        var project = DeclaredSchema.Read(request.Sources, convention);
        var replayed = ReplayedDirectory.Read(files, convention);
        var number = replayed.Set.Files.Count + 1;
        var name = request.Name ?? $"migration_{MigrationFileName.Numbered(number)}";

        var problems = project
            .Diagnostics.Concat(replayed.Diagnostics)
            .Concat(NameProblems(name, number, replayed.Set))
            .ToList();

        if (problems.Any(x => x.IsError))
        {
            return new MigrationProposal(problems, null);
        }

        var plan = PlanOf(request, project, replayed, convention);

        if (plan is { Refused.Count: > 0 })
        {
            return new MigrationProposal([.. problems, .. plan.Refused], null);
        }

        var unwritten = (plan?.Unwritten.Select(x => x.ToString()) ?? [])
            .Order(StringComparer.Ordinal)
            .ToList();

        if (TextOf(request, plan, replayed) is not { } text)
        {
            return new MigrationProposal(problems, null) { Unwritten = unwritten };
        }

        var fileName = MigrationFileName.Of(number, MigrationName.From(name)!.Value);

        var oldLock = files
            .Where(x => MigrationDirectoryFile.IsLock(x.Path))
            .Select(x => x.Text)
            .FirstOrDefault();

        var lockText = LockText.WithLine(oldLock, convention, fileName.Name, text);

        // What is to be written is read back first, and held to everything that the directory was held to.
        var after = ReplayedDirectory.Read(
            [
                .. files.Where(x => !MigrationDirectoryFile.IsLock(x.Path)),
                new MigrationDirectoryFile(fileName.FileName, text),
                new MigrationDirectoryFile(MigrationLock.FileName, lockText),
            ],
            convention
        );

        var broken = after.Diagnostics.Where(x => x.IsErrorBesidesTodo).ToList();

        return broken.Count > 0
            ? new MigrationProposal(broken, null)
            : new MigrationProposal(problems, new ProposedFile(fileName, text, lockText))
            {
                Unwritten = unwritten,
                Undecided = UndecidedIn(after, fileName),
            };
    }

    private static IReadOnlyList<DiagnosticInfo> UndecidedIn(
        ReplayedDirectory directory,
        MigrationFileName fileName
    ) =>
        [
            .. directory.Diagnostics.Where(x =>
                x.Descriptor == DiagnosticDescriptors.UndecidedChange
                && x.Location?.FilePath == fileName.FileName
            ),
        ];

    // None for a file that is left to be written by hand.
    private static MigrationPlan? PlanOf(
        MigrationRequest request,
        DeclaredSchema project,
        ReplayedDirectory replayed,
        NamingConvention convention
    ) =>
        request.IsEmpty
            ? null
            : MigrationPlanner.Plan(
                replayed.Replay.Final,
                SchemaShape.Of(project.Modules, convention),
                convention,
                project.Extensions
            );

    // Null when there is nothing to write.
    private static string? TextOf(
        MigrationRequest request,
        MigrationPlan? plan,
        ReplayedDirectory replayed
    )
    {
        if (request.IsEmpty)
        {
            // The module has to be one that the migrations give: without one the file is left empty.
            var modules = replayed.Replay.Final.Modules;

            return modules.Count > 0 ? $"module {modules[0].ModuleName};\n" : string.Empty;
        }

        return plan is { Text.Length: > 0 } ? plan.Text : null;
    }

    private static string ConventionProblem(List<string> written) =>
        written.Count > 1
            ? "The schema files of the project are under more than one naming convention."
            : $"'{written[0]}' is not a naming convention of schema files, which is snake_case or verbatim.";

    private static IEnumerable<DiagnosticInfo> NameProblems(
        string name,
        int number,
        MigrationSet set
    )
    {
        if (MigrationName.From(name) is not { } valid)
        {
            yield return UnusableName(
                $"'{name}' is not the name of a migration, which is of a-z, 0-9 and '_'."
            );

            yield break;
        }

        if (set.Files.FirstOrDefault(x => x.FileName.Name == valid) is { } taken)
        {
            yield return UnusableName(
                $"{taken.FileName.Label} and {MigrationFileName.Numbered(number)}_{name} have one name. Give the new one another."
            );
        }
    }

    private static DiagnosticInfo UnusableName(string message) =>
        new(
            DiagnosticDescriptors.UnusableMigrationName,
            Location: null,
            new EquatableArray<string>([message])
        );

    private static DiagnosticInfo Mismatch(string message) =>
        new(
            DiagnosticDescriptors.MigrationLockMismatch,
            Location: null,
            new EquatableArray<string>([message])
        );
}
