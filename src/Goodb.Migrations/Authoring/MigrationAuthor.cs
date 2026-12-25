using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.Migrations.Authoring.Files;
using Goodb.Migrations.Authoring.Planning;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Parsing;

namespace Goodb.Migrations.Authoring;

/// <summary>
/// <c>goodb migration create</c> (specs/031): the next migration and its line of the lock, or what keeps them from being
/// written.
/// </summary>
internal sealed class MigrationAuthor
{
    private readonly MigrationDirectory _directory;

    public MigrationAuthor(MigrationDirectory directory) => _directory = directory;

    public AuthoringResult Create(MigrationRequest request)
    {
        if (ConventionOf(request) is not { } convention)
        {
            return Refused(
                Mismatch(
                    "The schema files of the project are under more than one naming convention."
                )
            );
        }

        var project = ProjectSchema.Read(request.Sources, convention);
        var files = _directory.Read();
        var replayed = ReplayedDirectory.Read(files, convention);
        var number = replayed.Set.Files.Count + 1;
        var name = request.Name ?? $"migration_{Numbered(number)}";

        var problems = project
            .Diagnostics.Concat(replayed.Diagnostics)
            .Concat(NameProblems(name, number, replayed.Set))
            .ToList();

        if (problems.Any(AuthoringResult.IsError))
        {
            return new AuthoringResult(problems);
        }

        var text = TextOf(request, project, replayed, convention);

        if (text is null)
        {
            return new AuthoringResult(problems);
        }

        var fileName = $"{Numbered(number)}_{name}{MigrationFileName.Extension}";
        var old = files
            .Where(x => MigrationDirectoryFile.IsLock(x.Path))
            .Select(x => (string?)x.Text)
            .ToList();

        var lockText = LockText.WithLine(
            old.Count > 0 ? old[0] : null,
            convention,
            MigrationName.From(name)!.Value,
            text
        );

        // What is written is read back first, and held to everything that the directory was held to.
        var after = ReplayedDirectory.Read(
            [
                .. files.Where(x => !MigrationDirectoryFile.IsLock(x.Path)),
                new MigrationDirectoryFile(fileName, text),
                new MigrationDirectoryFile(MigrationLock.FileName, lockText),
            ],
            convention
        );

        var broken = after
            .Diagnostics.Where(x =>
                AuthoringResult.IsError(x) && x.Descriptor != DiagnosticDescriptors.UndecidedChange
            )
            .ToList();

        return broken.Count > 0
            ? new AuthoringResult(broken)
            : new AuthoringResult(problems, _directory.Add(fileName, text, lockText));
    }

    // Null when there is nothing to write.
    private static string? TextOf(
        MigrationRequest request,
        ProjectSchema project,
        ReplayedDirectory replayed,
        NamingConvention convention
    )
    {
        if (request.IsEmpty)
        {
            // The module has to be one that the migrations give: without one the file is left empty.
            var modules = replayed.State.Modules;

            return modules.Count > 0 ? $"module {modules[0].ModuleName};\n" : string.Empty;
        }

        var plan = MigrationPlanner.Plan(
            replayed.State,
            SchemaShape.Of(project.Modules, convention),
            convention
        );

        return plan.Text.Length == 0 ? null : plan.Text;
    }

    // Without files of a schema there is no convention to disagree about.
    private static NamingConvention? ConventionOf(MigrationRequest request) =>
        request.Sources.Select(x => x.NamingConvention).Distinct().ToList() switch
        {
            [] => NamingConvention.SnakeCase,
            [var written] => NamingConventions.FromWritten(written),
            _ => null,
        };

    private static IEnumerable<DiagnosticInfo> NameProblems(
        string name,
        int number,
        MigrationSet set
    )
    {
        if (MigrationName.From(name) is not { } valid)
        {
            yield return RepeatedName(
                $"'{name}' is not the name of a migration, which is of a-z, 0-9 and '_'."
            );

            yield break;
        }

        if (set.Files.FirstOrDefault(x => x.FileName.Name == valid) is { } taken)
        {
            yield return RepeatedName(
                $"{taken.FileName.Label} and {Numbered(number)}_{name} have one name. Give the new one another."
            );
        }
    }

    private static string Numbered(int number) =>
        number.ToString("D4", CultureInfo.InvariantCulture);

    private static AuthoringResult Refused(DiagnosticInfo problem) => new([problem]);

    private static DiagnosticInfo RepeatedName(string message) =>
        new(
            DiagnosticDescriptors.RepeatedMigrationName,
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
